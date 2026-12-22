using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;

namespace maas
{
    /// <summary>Provides application-specific behavior to supplement the default Application class.</summary>
    public partial class App : Application
    {
        private Window? _window;

        /// <summary>Initializes the singleton application object.</summary>
        public App()
        {
            InitializeComponent();

            // A binding failure is otherwise only a count on a toolbar. Tracing names the property and the
            // type it was looked for on, which is the difference between "99+" and a thing that can be fixed.
            DebugSettings.IsBindingTracingEnabled = true;
            DebugSettings.BindingFailed += (_, failure) => System.Diagnostics.Debug.WriteLine($"BINDING FAILED: {failure.Message}");

            // Every way an exception can end the app is written down before it does; eve-interface/Diagnostics/CrashRecord.cs.
            UnhandledException += (_, unhandled) => maas.Diagnostics.CrashRecord.Write(unhandled.Exception, $"Application.UnhandledException ({unhandled.Message})");
            AppDomain.CurrentDomain.UnhandledException += (_, unhandled) => maas.Diagnostics.CrashRecord.Write(unhandled.ExceptionObject as Exception, "AppDomain.UnhandledException");
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, unobserved) => maas.Diagnostics.CrashRecord.Write(unobserved.Exception, "TaskScheduler.UnobservedTaskException");
        }

        public const string ZoomSetting = "Zoom";

        // Each font role at this computer's Zoom, written into the dictionary that holds it, since Styles.xaml's own styles read their sizes from
        // there; a page drawn after this takes the new sizes.
        public static void ApplyZoom(int step)
        {
            foreach (var (key, pixels) in FontScale.DesktopResources(step))
            {
                var holder = Current.Resources.MergedDictionaries.LastOrDefault(dictionary => dictionary.ContainsKey(key)) ?? Current.Resources;
                holder[key] = pixels;
            }
        }

        /// <summary>Invoked when the application is launched.</summary>
        // One window: opening eve again, as the tray's Open Desktop App and Check for Updates do, brings the open one forward and checks for updates
        // there. The redirect waits on a worker thread, since waiting on this one can hang the start.
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            var main = Microsoft.Windows.AppLifecycle.AppInstance.FindOrRegisterForKey("eve");
            if (!main.IsCurrent)
            {
                var activation = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
                System.Threading.Tasks.Task.Run(() => main.RedirectActivationToAsync(activation).AsTask()).Wait();
                System.Diagnostics.Process.GetCurrentProcess().Kill();
                return;
            }
            ApplyZoom(FontScale.Step(LocalSetting.Read(ZoomSetting)));
            var window = new MainWindow();
            _window = window;
            main.Activated += (_, _) => window.DispatcherQueue.TryEnqueue(async () =>
            {
                window.Activate();
                await window.CheckForUpdatesAsync();
            });
            window.Activate();
        }
    }
}
