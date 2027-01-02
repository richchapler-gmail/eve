using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using maas.Azure;
using maas.Data;
using maas.Diagnostics;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace maas.Functions;

public static class Program
{
    public static void Main()
    {
        var builder = FunctionsApplication.CreateBuilder(Array.Empty<string>());

        builder.ConfigureFunctionsWebApplication();

        AddModelFunctions(builder.Services);

        var host = builder.Build();
        AnswerInvoke.Stopping = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        host.Run();
    }

    // What the fnGenerate, enrich_prompt, Transcribe and Prepare functions share: settings, one identity, one HttpClient and a Kusto client that never retries.
    private static void AddModelFunctions(IServiceCollection services)
    {
        var settings = FunctionSettings.Read(Environment.GetEnvironmentVariable);

        // The managed identity, cached per scope so each call pays for a token once an hour rather than once a call.
        var credential = CachingTokenCredential.Wrap(new DefaultAzureCredential());

        // Each request sets its own deadline, so the client's own timeout is off rather than a second, shorter clock.
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        // Begun as the worker starts, beside the host's own start, so the first question finds it done or under way.
        _ = OpenConnections.RunAsync(http, credential,
            [(settings.KustoQueryUri, DataExplorerScopes.Kusto), (settings.FoundryEmbeddingsUri, EmbedText.Scope)]);

        // The shared writer for the lines the host writes itself, made as the worker starts and handed to the HTTP edge: made on first use, a new worker
        // wrote no function's failure until one that asks for it had run. incident-a-new-worker-wrote-no-failures-to-logs
        var log = CreateAppLog(settings, credential);
        AnswerInvoke.FailureLog = log;

        services.AddSingleton(settings);
        services.AddSingleton(credential);
        services.AddSingleton(log);
        // Prepare is asked for only once a call meets a stopped cluster, since Prepare is itself built over this client.
        services.AddSingleton(provider => new NonRetryingKustoClient(http, credential, settings.KustoQueryUri, settings.KustoDatabase)
        {
            AskClusterState = () => provider.GetRequiredService<PrepareEntryPoints>().StartIfStoppedAsync(),
        });
        services.AddSingleton(_ => new AnthropicKeyCache(CreateKeyVaultSecretReader(settings, credential)));
        services.AddSingleton(_ => SendEvent.WithoutRetries(
            credential,
            () => FunctionSettings.Required(settings.EventHubNamespace, FunctionSettings.EventHubNamespaceSetting),
            () => FunctionSettings.Required(settings.EventHubName, SendEvent.RecordsHubSetting),
            TranscribeEntryPoints.HopTimeout));

        services.AddSingleton(provider => new GenerateEntryPoints(
            provider.GetRequiredService<AnthropicKeyCache>(),
            http,
            provider.GetRequiredService<NonRetryingKustoClient>(),
            settings,
            provider.GetRequiredService<SendEvent>().SendAsync));

        // embed_text, the one online embedding call, shared by Enrich, Transcribe and a trial's history load.
        var embed = new EmbedText(http, credential, settings.FoundryEmbeddingsUri, message => log.Warn(message, LogTypes.Function));
        services.AddSingleton(embed);

        services.AddSingleton(provider => new EnrichEntryPoints(
            provider.GetRequiredService<NonRetryingKustoClient>(),
            new EmbedTexts(embed.EmbedAsync),
            provider.GetRequiredService<SendEvent>().SendAsync,
            promptsKept: provider.GetRequiredService<PromptsKept>(), keepsPrompts: SwitchOn(provider, RecallRankSetting.PromptKept),
            tryThings: (body, token) => provider.GetRequiredService<TryTinNode>().RunAsync(body, token),
            // Thinking off, as a person is waiting.
            nameThings: new NameThings(token => provider.GetRequiredService<PromptTools>().InUseAsync(PromptTable.TinNode, token), async (prompt, turnId, given, token) =>
            {
                var (text, error, _) = await ModelWithEveryTokenThrough(provider, NamingModel(prompt), TinNaming.MaxTokens, TinNaming.Caller, ModelThinking.Off, turnId.Length > 0 ? [turnId] : null)(prompt, given, token).ConfigureAwait(false);
                return (text, error);
            }).RunAsync,
            tryNames: (body, token) => provider.GetRequiredService<TryTinNode>().NamesAsync(body, token)));

        // read_logs reads what the Logs page reads, through the same client every Data Explorer read uses.
        services.AddSingleton(provider => ReadLogs.Over(provider.GetRequiredService<NonRetryingKustoClient>()));
        services.AddSingleton(provider => new SendLog((row, token) => provider.GetRequiredService<SendEvent>().SendAsync(SendEvent.Encode(row, SendEvent.LogKind), token)));
        // get_cost reads the Costs, Rates, AzureCosts, AnthropicCosts and Transcripts tables as the function app's identity, as the desktop's Costs page reads them as the person.
        // Its store reads through the one client every Data Explorer read uses, as get_prices' does.
        DataExplorerCostStore? CostStore(IServiceProvider provider) => settings.KustoQueryUri is { Length: > 0 } && settings.KustoDatabase is { Length: > 0 } costDatabase
            ? new DataExplorerCostStore(costDatabase, EveTables.Costs, EveTables.Rates, DataExplorerCalls.StoreQuery(provider.GetRequiredService<NonRetryingKustoClient>()))
            : null;
        services.AddSingleton(provider => new GetCost(() => CostStore(provider), settings.TestResourceGroup));

        // find_answer reads what was said, the queue and Decisions for a question before it is asked, and weighs what it finds by the one embedder,
        // each line embedded once, since a day's count reads the same hundreds again.
        services.AddSingleton(provider => new FindAnswer(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()),
            EmbedOnce.Over(provider.GetRequiredService<EnrichEntryPoints>().QueryRowsAsync, embed.EmbedAsync, provider.GetRequiredService<SendEvent>().SendAsync,
                message => log.Warn(message, LogTypes.Function))));

        // get_citation reads the caller's own exchange behind a memory, through the same client.
        services.AddSingleton(provider => GetCitation.Over(provider.GetRequiredService<NonRetryingKustoClient>()));

        // The lexicon and benchmark tools keep their downloads in the app's own storage account, the one its host already reads as its
        // identity, a container each; their jobs go to a hub each on the records hub's namespace, and their rows to the cluster's ingestion endpoint.
        services.AddSingleton(provider => DataExplorerCalls.Over(provider.GetRequiredService<NonRetryingKustoClient>(),
            new NonRetryingKustoClient(http, credential, settings.KustoQueryUri is { } queryUri ? BulkIngestCommands.IngestionEndpoint(queryUri) : null, settings.KustoDatabase)));
        // get_prices and set_prices read Rates as get_cost does, and set_prices appends through the same command call the jobs use.
        services.AddSingleton(provider => new Prices(
            () => CostStore(provider),
            provider.GetRequiredService<DataExplorerCalls>().Command));
        // get_data_size reads the cluster's own statistics through that command call.
        services.AddSingleton(provider => new GetDataSize(provider.GetRequiredService<DataExplorerCalls>().Command));
        services.AddSingleton(provider => new GetFunctions(provider.GetRequiredService<DataExplorerCalls>().Command));
        services.AddSingleton(provider => new SearchCode(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>())));
        services.AddSingleton(provider => new ValidateQuery(provider.GetRequiredService<DataExplorerCalls>().Command));
        DownloadStorage Store(string container) => new(
            FunctionSettings.Required(Environment.GetEnvironmentVariable(FunctionSettings.StorageAccountSetting), FunctionSettings.StorageAccountSetting), StorageContainers.Named(container, Environment.GetEnvironmentVariable(StorageContainers.PrefixSetting)), credential, http);
        Func<string, CancellationToken, Task> Jobs(string hub)
        {
            var producer = new Lazy<global::Azure.Messaging.EventHubs.Producer.EventHubProducerClient>(() => new global::Azure.Messaging.EventHubs.Producer.EventHubProducerClient(
                FunctionSettings.Required(settings.EventHubNamespace, FunctionSettings.EventHubNamespaceSetting), hub, credential));
            return (message, token) => producer.Value.SendAsync(new[] { new global::Azure.Messaging.EventHubs.EventData(message) }, token);
        }
        services.AddSingleton(provider =>
        {
            var log = provider.GetRequiredService<AppLog>();
            return LoadLexicon.Over(Store(LoadLexicon.ContainerName), Jobs(Environment.GetEnvironmentVariable(SendEvent.LexiconJobsHubSetting) ?? SendEvent.LexiconJobsHubName), provider.GetRequiredService<DataExplorerCalls>(),
                line => log.Info(line, LogTypes.Import), line => log.Error(line, LogTypes.Import));
        });
        services.AddSingleton(provider =>
        {
            var log = provider.GetRequiredService<AppLog>();
            return new LoadBenchmark(Store(BenchmarkFiles.ContainerName), Jobs(Environment.GetEnvironmentVariable(SendEvent.BenchmarkJobsHubSetting) ?? SendEvent.BenchmarkJobsHubName), provider.GetRequiredService<DataExplorerCalls>(),
                line => log.Info(line, LogTypes.Import), line => log.Error(line, LogTypes.Import));
        });

        // Prepare warms in-process, through the same singletons the turns use.
        services.AddSingleton(provider => PrepareEntryPoints.Create(
            settings,
            credential,
            http,
            provider.GetRequiredService<AnthropicKeyCache>(),
            provider.GetRequiredService<NonRetryingKustoClient>(),
            provider.GetRequiredService<SendEvent>().ConnectAsync,
            line => provider.GetRequiredService<AppLog>().Info(line, LogTypes.Prepare)));

        // Beside the turns follow_bronze has in hand, in the container it has already.
        ReadingStorage TurnStorage() => new(FunctionSettings.Required(Environment.GetEnvironmentVariable(FunctionSettings.StorageAccountSetting), FunctionSettings.StorageAccountSetting),
            StorageContainers.Named(TurnClaims.ContainerName, Environment.GetEnvironmentVariable(StorageContainers.PrefixSetting)), credential);
        services.AddSingleton(provider => new PromptsKept(TurnStorage(), async token => (await provider.GetRequiredService<AnthropicKeyCache>().GetAsync(forceReread: false, token).ConfigureAwait(false)).Key));
        services.AddSingleton(provider => new TurnsSaid(TurnStorage(), DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>())));
        services.AddSingleton(provider =>
        {
            var sender = provider.GetRequiredService<SendEvent>();
            return new TranscribeEntryPoints(
                provider.GetRequiredService<NonRetryingKustoClient>(),
                credential,
                http,
                settings,
                sender.SendAsync,
                new EmbedTexts(embed.EmbedAsync),
                embedEntitiesAfterSend: true,
                sendMany: sender.SendAsync,
                // No restate model: a turn's memory is its atomic chunks alone, one call per side, since the one-line restatement was compound.
                // decision-a-turns-memory-is-its-atomic-chunks
                summarize: SummarizeThrough(provider),
                silverFollows: SwitchOn(provider, RecallRankSetting.SilverFollowsBronze),
                promptsKept: provider.GetRequiredService<PromptsKept>(),
                sendWhole: sender.SendWholeAsync,
                turnsSaid: provider.GetRequiredService<TurnsSaid>(),
                chunkPrompts: token => provider.GetRequiredService<PromptTools>().InUseAsync(PromptTable.BronzeChunk, token),
                modelFor: (instruction, token) => SummaryModelAsync(provider, instruction, token),
                bronzeNodes: provider.GetRequiredService<MakeBronzeNodes>());
        });
        services.AddSingleton(provider => new MakeBronzeNodes(token => provider.GetRequiredService<PromptTools>().InUseAsync(PromptTable.BronzeNode, token), SwitchOn(provider, RecallRankSetting.BronzeNodeReadsEve),
            provider.GetRequiredService<NodeTypeReader>().ReadAsync, NamingModel,
            (prompt, turnId, text, token) => AskThrough(provider, prompt, turnId, text, NamingModel(prompt), NodeMaking.MaxTokens, prompt.Caller, token)));
        static string NamingModel(ModelPrompt prompt) => JobModels.HeldModel(prompt.Job, EvaluationTools.EmbeddedCatalog()) ?? throw new InvalidOperationException($"No model is behind {prompt.Job.Name}, so nothing is named.");
        // Whether a switch such as Silver Follows Bronze is on, read once a minute, so a history load costs a read a minute; one that can't be read is off, as it is until the owner turns it on.
        static Func<CancellationToken, Task<bool>> SwitchOn(IServiceProvider provider, RecallRankSetting setting)
        {
            var query = DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>());
            (bool On, DateTimeOffset At) last = (false, DateTimeOffset.MinValue);
            return async token =>
            {
                if (DateTimeOffset.UtcNow - last.At < PromptTools.WordsKept)
                    return last.On;
                last = (setting.Count(await query(setting.LiveQuery, token).ConfigureAwait(false)) == 1, DateTimeOffset.UtcNow);
                return last.On;
            };
        }

        // The model each of eve's jobs is chosen to run on, the deployed one while none is chosen.
        services.AddSingleton(provider => new JobModelTools(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>()),
            EvaluationTools.EmbeddedCatalog(), job => job == JobModels.Chunk ? settings.SummaryModelFor(TurnSummary.Instruction)
                : settings.RestateModelInForce,
            warn: line => provider.GetRequiredService<AppLog>().Warn(line, "get_models")));
        // One reader, so Silver, Gold and the Prompts page go by the same types.
        services.AddSingleton(provider => new NodeTypeReader(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), warn: line => provider.GetRequiredService<AppLog>().Warn(line, NodeMaking.SilverFunctionName)));
        // The prompts whose words are data, read by the job that sends them and changed by a press on the web page.
        services.AddSingleton(provider => new PromptTools(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>()),
            provider.GetRequiredService<JobModelTools>().RunsOnAsync, warn: line => provider.GetRequiredService<AppLog>().Warn(line, PromptTable.GetFunctionName),
            rates: DataExplorerCalls.Rates(provider.GetRequiredService<NonRetryingKustoClient>()), types: provider.GetRequiredService<NodeTypeReader>().ReadAsync,
            say: line => provider.GetRequiredService<AppLog>().Info(line, PromptTable.SetFunctionName)));
        // Restating is not one of the chosen jobs, since no turn is restated; it keeps its deployed model.
        static Task<string> SummaryModelAsync(IServiceProvider provider, string instruction, CancellationToken token)
            => TurnSummary.IsRestate(instruction)
                ? Task.FromResult(provider.GetRequiredService<FunctionSettings>().SummaryModelFor(instruction))
                : provider.GetRequiredService<JobModelTools>().ForAsync(JobModels.Chunk, token);

        // A prompt asked about one side of a turn, again where its failure says a later ask may be answered.
        static Task<(string Summary, string Error)> AskThrough(IServiceProvider provider, string instruction, string turnId, string text, string model, int maxTokens, string caller, CancellationToken token)
            => AskForSummary.RunAsync(provider.GetRequiredService<GenerateEntryPoints>().GenerateAsync, new GenerateArguments(
                Prompt: text, Interpretation: string.Empty, Context: string.Empty, Model: model, MaxTokens: maxTokens, Instruction: instruction, Caller: caller, Channel: CostChannels.Automated, TurnId: turnId,
                Thinking: ModelThinking.Low), token);

        // A speaker's words cut into chunks on the job's model with its own Costs row, at the lowest effort: it files wishes, plans and jokes as
        // such where thinking off called nearly all of them fact. decision-every-summary-job-runs-on-haiku
        static Func<string, string, string, CancellationToken, Task<(string Summary, string Error)>> SummarizeThrough(IServiceProvider provider)
            => async (instruction, turnId, text, token) =>
            {
                try
                {
                    return await AskThrough(provider, instruction, turnId, text, await SummaryModelAsync(provider, instruction, token).ConfigureAwait(false), TurnSummary.MaxTokens, TurnSummary.CallerFor(instruction), token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    return (string.Empty, ExceptionText.Of(error));
                }
            };

        // run_turn reaches Enrich, fnGenerate and Transcribe through the same singletons their routes use, in this process.
        services.AddSingleton(provider => TurnEntryPoints.Create(
            settings,
            provider.GetRequiredService<NonRetryingKustoClient>(),
            provider.GetRequiredService<EnrichEntryPoints>(),
            provider.GetRequiredService<GenerateEntryPoints>(),
            provider.GetRequiredService<TranscribeEntryPoints>(),
            provider.GetRequiredService<SendEvent>().SendAsync,
            TrialEntryPoints.FunctionBuild(settings)));

        // The judge reaches the model through the same GenerateEntryPoints, so its call writes its own Costs row, and prices it from the same Rates.
        services.AddSingleton(provider =>
        {
            return new JudgeResponse(
                provider.GetRequiredService<GenerateEntryPoints>().GenerateAsync,
                DataExplorerCalls.Rates(provider.GetRequiredService<NonRetryingKustoClient>()));
        });

        services.AddSingleton(provider => SharedPurgeEntryPoints.Kusto(provider.GetRequiredService<NonRetryingKustoClient>(), provider.GetRequiredService<PromptsKept>()));

        // One store and one set of pieces for evaluate-run-step.
        services.AddSingleton(provider => TrialEntryPoints.KustoStore(provider.GetRequiredService<NonRetryingKustoClient>(), provider.GetRequiredService<SendEvent>().SendAsync));
        services.AddSingleton(provider => TrialEntryPoints.LocalPieces(
            provider.GetRequiredService<NonRetryingKustoClient>(),
            provider.GetRequiredService<TrialStore>(),
            provider.GetRequiredService<TurnEntryPoints>(),
            provider.GetRequiredService<TranscribeEntryPoints>(),
            provider.GetRequiredService<JudgeResponse>(),
            TrialEntryPoints.FunctionBuild(settings)));
        services.AddSingleton(provider => new TrialEntryPoints(
            provider.GetRequiredService<TrialStore>(),
            provider.GetRequiredService<TrialPieces>(),
            () => DateTimeOffset.UtcNow,
            () => Guid.NewGuid().ToString("N"))
        {
            Log = provider.GetRequiredService<AppLog>()
        });

        // eve's evaluation tools: the tables through the same Kusto client, and the trial pipeline started as the app's own identity.
        services.AddSingleton(provider =>
        {
            var kusto = provider.GetRequiredService<NonRetryingKustoClient>();
            return new EvaluationTools(
                DataExplorerCalls.TableQuery(kusto),
                DataExplorerCalls.TableCommand(kusto),
                (trial, token) => EvaluationTools.StartTrialAsync(http, credential, settings.DataExplorerClusterId, trial, token),
                EvaluationTools.EmbeddedCatalog(),
                TrialEntryPoints.FunctionBuild(settings),
                judge: token => provider.GetRequiredService<JobModelTools>().ForAsync(JobModels.Judge, token));
        });

        // The queue's and the journal's tools read and append their tables through the same Kusto client, a write the cluster refuses thrown, not swallowed.
        services.AddSingleton(provider => new QueueItems(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>()),
            ask: (model, instruction, prompt, token) => ModelWithUsageThrough(provider, model, QueueAsks.MaxTokens, QueueAsks.Caller)(instruction, prompt, token),
            askModel: token => provider.GetRequiredService<JobModelTools>().ForAsync(JobModels.QueueAsks, token),
            warn: message => AnswerInvoke.FailureLog?.Warn(message, LogTypes.Function), fail: message => AnswerInvoke.FailureLog?.Error(message, LogTypes.Function)));
        services.AddSingleton(provider => new TriageErrors(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>()),
            (rows, token) => provider.GetRequiredService<SendEvent>().SendAsync(SendEvent.LogKind, rows, token),
            readRuns: token => EvaluationTools.ReadJobRunsAsync(http, credential, settings.DataExplorerClusterId, DateTimeOffset.UtcNow, token)));
        services.AddSingleton(provider => new FindBottlenecks(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>())));
        // list_users reads Transcripts through the one client every Data Explorer read uses.
        services.AddSingleton(provider => new ListUsers(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>())));
        // add_user calls Microsoft Graph as the app's own identity; WEBSITE_SITE_NAME, set by Azure, names the instance's Eve Users.
        services.AddSingleton(new AddUser(
            async token => (await credential.GetTokenAsync(new TokenRequestContext(["https://graph.microsoft.com/.default"]), token).ConfigureAwait(false)).Token,
            http,
            Environment.GetEnvironmentVariable("WEBSITE_SITE_NAME"), settings.DefaultDomain, settings.EveUsersGroupId,
            message => AnswerInvoke.FailureLog?.Info(message, LogTypes.Function)));
        // Eve Remote's requests and answers wait in the app's own storage account, as the downloads do, in a container of their own.
        services.AddSingleton(provider => new HearthWork(
            new HearthWorkStorage(FunctionSettings.Required(Environment.GetEnvironmentVariable(FunctionSettings.StorageAccountSetting), FunctionSettings.StorageAccountSetting), StorageContainers.Named(HearthWork.ContainerName, Environment.GetEnvironmentVariable(StorageContainers.PrefixSetting)), credential),
            () => DateTimeOffset.UtcNow,
            Task.Delay,
            message => AnswerInvoke.FailureLog?.Info(message, LogTypes.Function)));
        // The home backup reads the export container alone, signs in the vault, and keeps its list beside what else is kept about Hearth.
        services.AddSingleton(provider =>
        {
            string account = FunctionSettings.Required(Environment.GetEnvironmentVariable(FunctionSettings.StorageAccountSetting), FunctionSettings.StorageAccountSetting);
            string Container(string name) => StorageContainers.Named(name, Environment.GetEnvironmentVariable(StorageContainers.PrefixSetting));
            string instance = FunctionSettings.Required(maas.Data.AddUser.InstanceName(Environment.GetEnvironmentVariable("WEBSITE_SITE_NAME")), "WEBSITE_SITE_NAME");
            return new HomeBackup(
                provider.GetRequiredService<HearthWork>(),
                new HearthWorkStorage(account, Container(HearthWork.ContainerName), credential),
                new BackupExportStorage(account, Container(StorageContainers.Export), credential),
                new KeyVaultBackupListKey(http, credential, FunctionSettings.Required(settings.KeyVaultUri, FunctionSettings.KeyVaultUriSetting), BackupList.SigningKeyName(instance)),
                () => Environment.GetEnvironmentVariable(HomeBackup.CertificateSetting),
                () => Environment.GetEnvironmentVariable(HomeBackup.GatewaySetting),
                () => DateTimeOffset.UtcNow,
                message => AnswerInvoke.FailureLog?.Info(message, LogTypes.Function),
                message => AnswerInvoke.FailureLog?.Error(message, LogTypes.Function));
        });
        services.AddSingleton(provider => new SendDeviceLog(provider.GetRequiredService<HearthWork>(), () => Environment.GetEnvironmentVariable(HomeBackup.GatewaySetting),
            (row, token) => provider.GetRequiredService<SendEvent>().SendAsync(SendEvent.Encode(row, SendEvent.LogKind), token)));
        // A manager's reading keeps its place in the same account between two ticks of the factory's clock.
        services.AddSingleton(provider => new RunWaitingJobs(
            async token =>
            {
                var report = PrepareReport.Read(await provider.GetRequiredService<PrepareEntryPoints>().PrepareConversationAsync(token).ConfigureAwait(false));
                foreach (string line in report?.EvidenceLines ?? [])
                    provider.GetRequiredService<AppLog>().Warn(line, LogTypes.Prepare);
                return (report?.Ready == true, report?.ClusterState ?? "unknown");
            },
            DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()),
            provider.GetRequiredService<QueueItems>().SetAsync,
            new ReadingStorage(FunctionSettings.Required(Environment.GetEnvironmentVariable(FunctionSettings.StorageAccountSetting), FunctionSettings.StorageAccountSetting), StorageContainers.Named(ReadingStorage.ContainerName, Environment.GetEnvironmentVariable(StorageContainers.PrefixSetting)), credential),
            repository => new ReadRepository(http, repository),
            provider.GetRequiredService<GenerateEntryPoints>().GenerateAsync,
            async (job, family, token) => family.Length == 0 ? await provider.GetRequiredService<JobModelTools>().ForAsync(job.Model, token).ConfigureAwait(false)
                : EvaluationTools.EmbeddedCatalog() is var catalog && catalog.OfSize(family) is { } sized ? sized.Model
                : catalog.Families.FirstOrDefault(each => string.Equals(each, family, StringComparison.OrdinalIgnoreCase)) is { } known ? catalog.Newest(known).Model : null,
            DataExplorerCalls.Rates(provider.GetRequiredService<NonRetryingKustoClient>()),
            line => provider.GetRequiredService<AppLog>().Info(line, LogTypes.Function),
            line => provider.GetRequiredService<AppLog>().Error(line, LogTypes.Function),
            findBottlenecks: provider.GetRequiredService<FindBottlenecks>().RunAsync,
            makeGold: [(GoldMaking.ToolName, provider.GetRequiredService<GoldTools>().MakeDueAsync), (NodeMaking.GoldFunctionName, provider.GetRequiredService<NodeTools>().MakeDueAsync), (NodeBackfill.ToolName, provider.GetRequiredService<NodeTools>().BackfillDueAsync)],
            gather: provider.GetRequiredService<HearthWork>().GatherChangeAsync,
            looks: ManagerJobs.All,
            shortenNotes: provider.GetRequiredService<QueueItems>().ShortenNotesAsync,
            releaseQuietWork: new ReleaseQuietWork(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), provider.GetRequiredService<QueueItems>().SetAsync).RunAsync,
            // No stepUp: every job on the clock stays on the model chosen for it, so one a small model cannot do comes back to eve and never moves to a dearer one by itself.
            readCosts: provider.GetRequiredService<GetCost>().ReadAsync,
            readLogs: provider.GetRequiredService<ReadLogs>().ReadAsync,
            putLive: provider.GetRequiredService<QueueItems>().PutLiveAsync,
            findNewModels: async token => NewModels.Find(await NewModels.ListAsync(http, (await provider.GetRequiredService<AnthropicKeyCache>().GetAsync(forceReread: false, token).ConfigureAwait(false)).Key, token).ConfigureAwait(false),
                EvaluationTools.EmbeddedCatalog())));
        // What a chat asked for waits in the same account for a person's press on the web page, which alone starts these.
        services.AddSingleton(provider => new OwnerPress(
            new WaitingAskStorage(FunctionSettings.Required(Environment.GetEnvironmentVariable(FunctionSettings.StorageAccountSetting), FunctionSettings.StorageAccountSetting), StorageContainers.Named(OwnerPress.ContainerName, Environment.GetEnvironmentVariable(StorageContainers.PrefixSetting)), credential),
            () => DateTimeOffset.UtcNow,
            new Dictionary<string, Func<System.Text.Json.Nodes.JsonObject, CancellationToken, Task<System.Text.Json.Nodes.JsonNode?>>>
            {
                [HearthWork.StartFunctionName] = provider.GetRequiredService<HearthWork>().StartAsync,
                [ConfigureAnswer.SetInstructionFunctionName] = provider.GetRequiredService<ConfigureTools>().SetInstructionAsync,
                [PromptTable.SetFunctionName] = provider.GetRequiredService<PromptTools>().SetAsync,
                [AddUser.FunctionName] = provider.GetRequiredService<AddUser>().RunAsync,
                [maas.Purge.PurgeRecordedData.ToolName] = async (body, token) => await provider.GetRequiredService<SharedPurgeEntryPoints>().PurgeDataAsync(body, token).ConfigureAwait(false),
            },
            message => AnswerInvoke.FailureLog?.Info(message, LogTypes.Function),
            provider.GetRequiredService<QueueItems>().GetApprovalsAsync, provider.GetRequiredService<QueueItems>().AnswerApprovalAsync));
        // The photos' pictures wait in the same account, in a private container of their own; their rows go through the records hub as every record does.
        services.AddSingleton(provider => new Photos(
            DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()),
            new PhotoStorage(FunctionSettings.Required(Environment.GetEnvironmentVariable(FunctionSettings.StorageAccountSetting), FunctionSettings.StorageAccountSetting), StorageContainers.Named(PhotosTable.ContainerName, Environment.GetEnvironmentVariable(StorageContainers.PrefixSetting)), credential),
            new EmbedTexts(embed.EmbedAsync),
            provider.GetRequiredService<SendEvent>().SendAsync));
        services.AddSingleton(provider => new Journal(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>())));
        services.AddSingleton(provider => new Decisions(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>()),
            warn: message => AnswerInvoke.FailureLog?.Warn(message, LogTypes.Function)));
        services.AddSingleton(provider => new ExcludedWords(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>())));
        services.AddSingleton(provider => new DictionaryWords(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>())));
        // Beside the managers' readings, in the container run_waiting_jobs has already.
        ClockTries Tries(string job) => new(new ReadingStorage(FunctionSettings.Required(Environment.GetEnvironmentVariable(FunctionSettings.StorageAccountSetting), FunctionSettings.StorageAccountSetting),
            StorageContainers.Named(ReadingStorage.ContainerName, Environment.GetEnvironmentVariable(StorageContainers.PrefixSetting)), credential), job, GoldMaking.MostWaited);
        services.AddSingleton(provider => new NodeTools(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()),
            (model, instruction, prompt, turnIds, token) => ModelWithUsageThrough(provider, model, NodeMaking.MaxTokens, instruction.Caller, ModelThinking.Low, turnIds)(instruction, prompt, token),
            provider.GetRequiredService<JobModelTools>().ForAsync, new EmbedTexts(embed.EmbedAsync),
            provider.GetRequiredService<SendEvent>().SendAsync, provider.GetRequiredService<SendEvent>().SendWholeAsync, prompts: provider.GetRequiredService<PromptTools>().InForceAsync, tries: Tries(NodeMaking.GoldFunctionName), types: provider.GetRequiredService<NodeTypeReader>().ReadAsync,
            byPrompt: SwitchOn(provider, RecallRankSetting.BronzeNodesFromPrompt), bronze: provider.GetRequiredService<MakeBronzeNodes>(), backfillTries: Tries(NodeBackfill.ToolName)));
        // Small, the owner's choice of December 29, 2026, whatever Re-Chunk is set to, at the effort its words were tried at.
        services.AddSingleton(provider =>
        {
            string model = EvaluationTools.EmbeddedCatalog().OfSize(ModelSizes.Small)?.Model ?? throw new InvalidOperationException("No model is behind the size Small, so no Silver can be made.");
            return new SilverTools(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()),
                // A prompt whose row names a size of its own runs on that.
                (prompt, given, turnIds, token) => ModelThrough(provider, JobModels.HeldModel(prompt.Job, EvaluationTools.EmbeddedCatalog()) ?? model, SilverMaking.MaxTokens, SilverMaking.Caller, ModelThinking.Low, turnIds)(prompt, given, token),
                model, new EmbedTexts(embed.EmbedAsync), provider.GetRequiredService<SendEvent>().SendWholeAsync, provider.GetRequiredService<PromptTools>().InForceAsync,
                nodes: provider.GetRequiredService<NodeTools>().FollowAsync,
                claims: new TurnClaims(TurnStorage()), turnsSaid: provider.GetRequiredService<TurnsSaid>());
        });
        services.AddSingleton(provider => new GoldTools(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()),
            (prompt, given, turnIds, token) => ModelThrough(provider, JobModels.HeldModel(prompt.Job, EvaluationTools.EmbeddedCatalog()) ?? throw new InvalidOperationException($"No model is behind {prompt.Job.Name}, so no Gold can be made."),
                GoldMaking.MaxTokens, GoldMaking.Caller, ModelThinking.Low, turnIds)(prompt, given, token),
            provider.GetRequiredService<PromptTools>().InForceAsync, prompt => JobModels.HeldModel(prompt.Job, EvaluationTools.EmbeddedCatalog()) ?? string.Empty,
            new EmbedTexts(embed.EmbedAsync), provider.GetRequiredService<SendEvent>().SendWholeAsync, tries: Tries(GoldMaking.ToolName)));
        // The words typed on the Prompts page, put through the same steps; what it is given can write a Costs row and nothing else.
        services.AddSingleton(provider => new TryPrompts(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), provider.GetRequiredService<PromptTools>().InForceAsync,
            provider.GetRequiredService<JobModelTools>().RunsOnAsync, DataExplorerCalls.Rates(provider.GetRequiredService<NonRetryingKustoClient>()),
            TryAsk(provider, ModelThinking.Low), new EmbedTexts(embed.EmbedAsync), types: provider.GetRequiredService<NodeTypeReader>().ReadAsync));
        // try_recall's things: haiku with thinking off, as a person waiting would have it.
        services.AddSingleton(provider => new TryTinNode(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), (query, token) => provider.GetRequiredService<EnrichEntryPoints>().QueryRowsAsync(query, token),
            provider.GetRequiredService<PromptTools>().InForceAsync, provider.GetRequiredService<JobModelTools>().RunsOnAsync, DataExplorerCalls.Rates(provider.GetRequiredService<NonRetryingKustoClient>()),
            TryAsk(provider, ModelThinking.Off), new EmbedTexts(embed.EmbedAsync), provider.GetRequiredService<NodeTypeReader>().ReadAsync));
        services.AddSingleton(provider => new Metadata(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>())));
        services.AddSingleton(provider => new ConfigureTools(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>())));
        services.AddSingleton(provider => new BenchmarkTools(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), DataExplorerCalls.TableCommand(provider.GetRequiredService<NonRetryingKustoClient>())));
        Func<string, CancellationToken, Task<string>> TextQuery(NonRetryingKustoClient kusto) => async (csl, token) =>
        {
            var reply = await kusto.QueryV2Async(csl, TrialEntryPoints.KustoTimeout, token).ConfigureAwait(false);
            if (!reply.IsSuccess)
                throw new InvalidOperationException($"Azure Data Explorer answered {reply.Status}: {JsonKinds.Truncate(reply.Text, 400)}");
            return reply.Finished().Text;
        };
        services.AddSingleton(provider => new OperationalTools(DataExplorerCalls.TableQuery(provider.GetRequiredService<NonRetryingKustoClient>()), TextQuery(provider.GetRequiredService<NonRetryingKustoClient>()),
            readNightly: token => EvaluationTools.ReadNightlyAsync(http, credential, settings.DataExplorerClusterId, DateTimeOffset.UtcNow, token),
            distill: (model, instruction, prompt, token) => ModelThrough(provider, model, ChunkDistilling.MaxTokens, ChunkDistilling.Caller)(instruction, prompt, token),
            sendRecords: provider.GetRequiredService<SendEvent>().SendAsync,
            sendWhole: provider.GetRequiredService<SendEvent>().SendWholeAsync,
            rechunk: (model, instruction, prompt, token) => ModelThrough(provider, model, ChunkRechunking.MaxTokens, ChunkRechunking.Caller)(instruction, prompt, token),
            compare: (model, thinking, instruction, prompt, token) => ModelWithUsageThrough(provider, model, TurnSummary.MaxTokens, ChunkingComparison.Caller, thinking)(instruction, prompt, token),
            judgeNodes: (model, instruction, prompt, token) => ModelWithUsageThrough(provider, model, NodeJudging.MaxTokens, NodeJudging.Caller, ModelThinking.Low)(instruction, prompt, token),
            modelFor: provider.GetRequiredService<JobModelTools>().ForAsync,
            clusterState: provider.GetRequiredService<PrepareEntryPoints>().StartIfStoppedAsync,
            embed: new EmbedTexts(embed.EmbedAsync),
            readPortraits: provider.GetRequiredService<Photos>().ReadPortraitsAsync,
            readRuns: token => EvaluationTools.ReadJobRunsAsync(http, credential, settings.DataExplorerClusterId, DateTimeOffset.UtcNow, token),
            silver: provider.GetRequiredService<SilverTools>(),
            prompts: provider.GetRequiredService<PromptTools>().InForceAsync,
            judgePrompt: token => provider.GetRequiredService<PromptTools>().KeptAsync(NodeJudging.Instruction, token),
            byPrompt: SwitchOn(provider, RecallRankSetting.BronzeNodesFromPrompt),
            types: provider.GetRequiredService<NodeTypeReader>().ReadAsync));
    }

    // A model call through fnGenerate, so it writes its own Costs row under its Caller, such as distill-chunks.
    static Func<string, string, CancellationToken, Task<(string Text, string Error)>> ModelThrough(IServiceProvider provider, string model, int maxTokens, string caller, string thinking = ModelThinking.Off,
        IReadOnlyList<string>? turnIds = null)
    {
        var call = ModelWithUsageThrough(provider, model, maxTokens, caller, thinking, turnIds);
        return async (instruction, prompt, token) =>
        {
            var (text, error, _, _) = await call(instruction, prompt, token).ConfigureAwait(false);
            return (text, error);
        };
    }

    // A model call through fnGenerate that also hands back its tokens, so a tool can show what one run used beside its Costs row. Thinking is off:
    // Haiku thinks by default, and its thinking spent the whole of MaxTokens, leaving Re-Chunk an empty or cut-off reply.
    static Func<string, string, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>> ModelWithUsageThrough(IServiceProvider provider, string model, int maxTokens, string caller,
        string thinking = ModelThinking.Off, IReadOnlyList<string>? turnIds = null)
    {
        var call = ModelWithEveryTokenThrough(provider, model, maxTokens, caller, thinking, turnIds);
        return async (instruction, prompt, token) =>
        {
            var (text, error, usage) = await call(instruction, prompt, token).ConfigureAwait(false);
            return (text, error, Tokens(usage, "inputTokens"), Tokens(usage, "outputTokens"));
        };
    }

    // A try's call, under its own name in Costs, with every token it used.
    static TryPrompts.Ask TryAsk(IServiceProvider provider, string thinking)
        => async (model, maxTokens, instruction, given, token) =>
        {
            var (text, error, usage) = await ModelWithEveryTokenThrough(provider, model, maxTokens, PromptTrial.Caller, thinking)(instruction, given, token).ConfigureAwait(false);
            return new TryPrompts.Reply(text, error, Tokens(usage, "inputTokens"), Tokens(usage, "cacheWriteInputTokens"), Tokens(usage, "cacheReadInputTokens"), Tokens(usage, "outputTokens"));
        };

    private static long Tokens(System.Text.Json.Nodes.JsonObject? usage, string name) => usage?[name] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue(out long count) ? count : 0;

    // The same call with its whole usage, those read from the cache and written to it apart, since each has a price of its own.
    // turnIds are the turns whose memory it makes, so what a turn cost can be added up; none for a call that is for no turn.
    static Func<string, string, CancellationToken, Task<(string Text, string Error, System.Text.Json.Nodes.JsonObject? Usage)>> ModelWithEveryTokenThrough(IServiceProvider provider, string model, int maxTokens, string caller, string thinking,
        IReadOnlyList<string>? turnIds = null)
        => async (instruction, prompt, token) =>
        {
            try
            {
                var output = await provider.GetRequiredService<GenerateEntryPoints>().GenerateAsync(new GenerateArguments(
                    Prompt: prompt, Interpretation: string.Empty, Context: string.Empty, Model: model, MaxTokens: maxTokens,
                    Instruction: instruction, Caller: caller, Channel: CostChannels.Automated, TurnId: null, Thinking: thinking, TurnIds: turnIds), token).ConfigureAwait(false);
                var usage = output["usage"] as System.Text.Json.Nodes.JsonObject;
                if (!JsonKinds.IsTruthy(output["ok"]))
                    return (string.Empty, JsonKinds.StringOrNull(output["failure"]?["message"]) ?? "the model call failed", usage);
                return (JsonKinds.StringOrNull(output["response"]) ?? string.Empty, string.Empty, usage);
            }
            catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
            {
                return (string.Empty, ExceptionText.Of(error), null);
            }
        };

    // The vault client is built on first read, so a missing vault setting fails the call that needs the key and not the app's start.
    private static Func<CancellationToken, Task<string>> CreateKeyVaultSecretReader(FunctionSettings settings, TokenCredential credential)
    {
        var client = new Lazy<SecretClient>(() => new SecretClient(
            new Uri(FunctionSettings.Required(settings.KeyVaultUri, FunctionSettings.KeyVaultUriSetting)),
            credential));

        return async cancellationToken =>
        {
            string name = FunctionSettings.Required(settings.AnthropicSecretName, FunctionSettings.AnthropicSecretNameSetting);
            KeyVaultSecret secret = await client.Value.GetSecretAsync(name, cancellationToken: cancellationToken).ConfigureAwait(false);
            return secret.Value;
        };
    }

    // An unconfigured writer is not fatal: the work is the job, narrating it is not, and ILogger still gets every line.
    private static AppLog CreateAppLog(FunctionSettings settings, TokenCredential credential)
    {
        // A function app's machine name is a worker's, so it names itself; a request that names its sender is logged under that instead.
        AppLog.HostSource = "eve-functions";
        var log = new AppLog { Component = LogTypes.Prepare };

        if (string.IsNullOrWhiteSpace(settings.EventHubNamespace) || string.IsNullOrWhiteSpace(settings.EventHubName))
            return log;

        try
        {
            // The function app's own managed identity, the cached one every other call uses. No key is held here.
            log.StreamTo(new EventHubAppLogSink(
                new SendEvent(credential, settings.EventHubNamespace, settings.EventHubName)));
        }
        catch (Exception)
        {
            // Swallowed for the reason above. The failure is reported by the first line that tries
            // to reach the sink, through AppLog.SinkFailed, rather than by refusing to start.
        }

        return log;
    }
}
