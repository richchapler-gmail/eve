using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace maas.Data;

// An answer from Hearth only its asker can read. Azure keeps a deleted blob for days, so an answer that must leave no copy there is locked to a key made
// for this one ask and held in the asker's memory alone. decision-a-picture-from-hearth-crosses-the-cloud-locked
public sealed class SealedAnswer : IDisposable
{
    public const string KeyField = "sealFor";
    public const string WordsField = "sealed";
    private const string MadeForField = "madeFor", NonceField = "nonce", TagField = "tag";

    private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public string PublicKey => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());

    public static JsonObject Seal(JsonObject answer, string publicKey)
    {
        ArgumentNullException.ThrowIfNull(answer);
        using var asker = ECDiffieHellman.Create();
        try { asker.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _); }
        catch (Exception exception) when (exception is FormatException or CryptographicException) { throw new ArgumentException($"{KeyField} is no key to lock the answer to, so it is not sent."); }
        using var own = ECDiffieHellman.Create(asker.ExportParameters(false).Curve);
        byte[] words = Encoding.UTF8.GetBytes(answer.ToJsonString()), locked = new byte[words.Length];
        byte[] nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize), tag = new byte[AesGcm.TagByteSizes.MaxSize];
        using var cipher = new AesGcm(own.DeriveKeyFromHash(asker.PublicKey, HashAlgorithmName.SHA256), tag.Length);
        cipher.Encrypt(nonce, words, locked, tag);
        return new JsonObject
        {
            [WordsField] = Convert.ToBase64String(locked), [MadeForField] = Convert.ToBase64String(own.ExportSubjectPublicKeyInfo()),
            [NonceField] = Convert.ToBase64String(nonce), [TagField] = Convert.ToBase64String(tag),
        };
    }

    public JsonObject Open(JsonObject answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        byte[] Bytes(string field) => Convert.FromBase64String(answer[field]!.GetValue<string>());
        using var hearth = ECDiffieHellman.Create();
        hearth.ImportSubjectPublicKeyInfo(Bytes(MadeForField), out _);
        byte[] locked = Bytes(WordsField), tag = Bytes(TagField), words = new byte[locked.Length];
        using var cipher = new AesGcm(_key.DeriveKeyFromHash(hearth.PublicKey, HashAlgorithmName.SHA256), tag.Length);
        cipher.Decrypt(Bytes(NonceField), locked, tag, words);
        return JsonNode.Parse(words)!.AsObject();
    }

    public void Dispose() => _key.Dispose();
}
