// The owner's side of the home backup, run by make-backup-key.ps1 and restore-backup.ps1 with nothing of eve's. It is C# 5, since that is what
// Windows PowerShell 5.1 compiles. The order is signature, then unlock, then the plain hash, and nothing is used before that hash passes.
// The pragma is for eve-tests, which compiles this with nullable checks that C# 5 has no words for.
#pragma warning disable 8600, 8602, 8604, 8618
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace maas.Restore
{
    public sealed class RestoreStoppedException : Exception
    {
        public RestoreStoppedException(string why) : base(why) { }
    }

    // Just enough of DER to read and write RSA keys and to open a locked piece, the same on every version of .NET.
    internal sealed class Der
    {
        private readonly byte[] _bytes;
        private int _at;
        private readonly int _end;
        private readonly bool _open;

        public Der(byte[] bytes) : this(bytes, 0, bytes.Length, false) { }

        private Der(byte[] bytes, int from, int end, bool open)
        {
            _bytes = bytes;
            _at = from;
            _end = end;
            _open = open;
        }

        public bool More
        {
            get { return _at < _end && !(_open && _at + 1 < _end && _bytes[_at] == 0 && _bytes[_at + 1] == 0); }
        }

        public int Tag
        {
            get { Need(1); return _bytes[_at]; }
        }

        private void Need(int count)
        {
            if (count < 0 || _at + count > _end)
                throw new FormatException("cut short");
        }

        // The content of the next value, which may be of indefinite length, as a stream-written CMS message is.
        public Der Next(int tag)
        {
            Need(2);
            if (_bytes[_at] != tag)
                throw new FormatException("not what was expected");
            _at++;
            int length = _bytes[_at++];
            if (length == 0x80)
            {
                Der inside = new Der(_bytes, _at, _end, true);
                Der walk = new Der(_bytes, _at, _end, true);
                while (walk.More)
                    walk.Skip();
                walk.Need(2);
                _at = walk._at + 2;
                return inside;
            }
            if (length > 0x80)
            {
                int count = length & 0x7f;
                if (count > 3)
                    throw new FormatException("too long");
                Need(count);
                length = 0;
                for (int i = 0; i < count; i++)
                    length = length * 256 + _bytes[_at++];
            }
            Need(length);
            Der content = new Der(_bytes, _at, _at + length, false);
            _at += length;
            return content;
        }

        public void Skip() { Next(Tag); }

        public byte[] Rest()
        {
            byte[] rest = new byte[_end - _at];
            Array.Copy(_bytes, _at, rest, 0, rest.Length);
            _at = _end;
            return rest;
        }

        // The bytes of an octet string that may come in several parts.
        public void Gather(int tag, MemoryStream into)
        {
            bool parted = (tag & 0x20) != 0;
            Der content = Next(tag);
            if (!parted)
            {
                byte[] bytes = content.Rest();
                into.Write(bytes, 0, bytes.Length);
                return;
            }
            while (content.More)
                content.Gather(content.Tag, into);
        }

        public byte[] Integer()
        {
            byte[] value = Next(0x02).Rest();
            int zeros = 0;
            while (zeros < value.Length - 1 && value[zeros] == 0)
                zeros++;
            byte[] trimmed = new byte[value.Length - zeros];
            Array.Copy(value, zeros, trimmed, 0, trimmed.Length);
            return trimmed;
        }

        public static byte[] Write(int tag, params byte[][] content)
        {
            MemoryStream body = new MemoryStream();
            foreach (byte[] each in content)
                body.Write(each, 0, each.Length);
            MemoryStream whole = new MemoryStream();
            whole.WriteByte((byte)tag);
            long length = body.Length;
            if (length < 128)
                whole.WriteByte((byte)length);
            else
            {
                int count = length < 256 ? 1 : length < 65536 ? 2 : 3;
                whole.WriteByte((byte)(0x80 | count));
                for (int i = count - 1; i >= 0; i--)
                    whole.WriteByte((byte)(length >> (8 * i)));
            }
            body.WriteTo(whole);
            return whole.ToArray();
        }

        public static byte[] WriteInteger(byte[] value)
        {
            int zeros = 0;
            while (zeros < value.Length - 1 && value[zeros] == 0)
                zeros++;
            int pad = (value[zeros] & 0x80) != 0 ? 1 : 0;
            byte[] content = new byte[value.Length - zeros + pad];
            Array.Copy(value, zeros, content, pad, value.Length - zeros);
            return Write(0x02, content);
        }
    }

    public static class BackupKey
    {
        private const string PrivateLabel = "RSA PRIVATE KEY";
        private const string PublicLabel = "PUBLIC KEY";

        // PKCS#1 as PEM, which openssl reads too.
        public static string PrivateKeyPem(RSAParameters key)
        {
            byte[] der = Der.Write(0x30, Der.WriteInteger(new byte[] { 0 }), Der.WriteInteger(key.Modulus), Der.WriteInteger(key.Exponent), Der.WriteInteger(key.D),
                Der.WriteInteger(key.P), Der.WriteInteger(key.Q), Der.WriteInteger(key.DP), Der.WriteInteger(key.DQ), Der.WriteInteger(key.InverseQ));
            StringBuilder pem = new StringBuilder("-----BEGIN " + PrivateLabel + "-----\n");
            string text = Convert.ToBase64String(der);
            for (int at = 0; at < text.Length; at += 64)
                pem.Append(text, at, Math.Min(64, text.Length - at)).Append('\n');
            return pem.Append("-----END " + PrivateLabel + "-----\n").ToString();
        }

        // Spaces and line breaks are passed over, since a key typed back from paper or pasted from a note rarely keeps its lines.
        private static byte[] Body(string pem, string label)
        {
            string begin = "-----BEGIN " + label + "-----", end = "-----END " + label + "-----";
            int from = pem.IndexOf(begin, StringComparison.Ordinal), to = pem.IndexOf(end, StringComparison.Ordinal);
            if (from < 0 || to < from)
                throw new FormatException("no " + label.ToLowerInvariant() + " is there, from its BEGIN line to its END line");
            StringBuilder text = new StringBuilder();
            foreach (char letter in pem.Substring(from + begin.Length, to - from - begin.Length))
                if (!char.IsWhiteSpace(letter))
                    text.Append(letter);
            return Convert.FromBase64String(text.ToString());
        }

        public static RSAParameters ReadPrivateKey(string pem)
        {
            Der key = new Der(Body(pem, PrivateLabel)).Next(0x30);
            key.Integer();
            RSAParameters read = new RSAParameters();
            read.Modulus = key.Integer();
            read.Exponent = key.Integer();
            int size = read.Modulus.Length, half = (size + 1) / 2;
            read.D = Sized(key.Integer(), size);
            read.P = Sized(key.Integer(), half);
            read.Q = Sized(key.Integer(), half);
            read.DP = Sized(key.Integer(), half);
            read.DQ = Sized(key.Integer(), half);
            read.InverseQ = Sized(key.Integer(), half);
            return read;
        }

        private static byte[] Sized(byte[] value, int size)
        {
            if (value.Length > size)
                throw new FormatException("not an RSA key");
            byte[] sized = new byte[size];
            Array.Copy(value, 0, sized, size - value.Length, value.Length);
            return sized;
        }

        public static RSAParameters ReadPublicKey(string pem)
        {
            Der info = new Der(Body(pem, PublicLabel)).Next(0x30);
            info.Next(0x30);
            byte[] bits = info.Next(0x03).Rest();
            if (bits.Length < 2 || bits[0] != 0)
                throw new FormatException("not an RSA public key");
            byte[] inner = new byte[bits.Length - 1];
            Array.Copy(bits, 1, inner, 0, inner.Length);
            Der key = new Der(inner).Next(0x30);
            RSAParameters read = new RSAParameters();
            read.Modulus = key.Integer();
            read.Exponent = key.Integer();
            return read;
        }
    }

    public static class LockedPiece
    {
        private const string EnvelopedData = "2A864886F70D010703";
        private const string Rsa = "2A864886F70D010101";
        private const string Aes256Cbc = "60864801650304012A";

        private static string Name(Der from)
        {
            return BitConverter.ToString(from.Next(0x06).Rest()).Replace("-", "");
        }

        // A CMS enveloped data message with one recipient, RSA over an AES-256 key: what the function app writes. Its bytes are not to be trusted
        // until the whole file's hash has passed, since nothing here proves who wrote them.
        public static byte[] Open(byte[] message, RSA key)
        {
            Der outer = new Der(message).Next(0x30);
            if (Name(outer) != EnvelopedData)
                throw new FormatException("not a locked message");
            Der data = outer.Next(0xA0).Next(0x30);
            data.Skip();
            if (data.Tag == 0xA0)
                data.Skip();
            Der recipient = data.Next(0x31).Next(0x30);
            recipient.Skip();
            recipient.Skip();
            if (Name(recipient.Next(0x30)) != Rsa)
                throw new FormatException("locked another way than expected");
            byte[] wrapped = recipient.Next(0x04).Rest();

            Der content = data.Next(0x30);
            content.Skip();
            Der algorithm = content.Next(0x30);
            if (Name(algorithm) != Aes256Cbc)
                throw new FormatException("locked another way than expected");
            byte[] start = algorithm.Next(0x04).Rest();
            MemoryStream locked = new MemoryStream();
            content.Gather(content.Tag, locked);

            byte[] secret = key.Decrypt(wrapped, RSAEncryptionPadding.Pkcs1);
            try
            {
                using (Aes aes = Aes.Create())
                {
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    using (ICryptoTransform unlock = aes.CreateDecryptor(secret, start))
                    {
                        byte[] bytes = locked.ToArray();
                        return unlock.TransformFinalBlock(bytes, 0, bytes.Length);
                    }
                }
            }
            finally
            {
                Array.Clear(secret, 0, secret.Length);
            }
        }
    }

    public static class RestoreBackup
    {
        private sealed class Listed
        {
            public string Night;
            public string Certificate = "";
            public readonly List<string[]> Files = new List<string[]>();
            public readonly List<string> Erased = new List<string>();
        }

        // Unlocks one night into a new folder, stopping at the first thing that does not match; what it unlocked is deleted at the end, also when it
        // stops, unless it is to be kept. night is yyyy-MM-dd, or empty for the newest. Returns how many files matched.
        public static int Run(string backupFolder, RSA privateKey, string signingPublicPem, string outputFolder, string night, bool keep, Action<string> say)
        {
            string output = Path.GetFullPath(outputFolder);
            if (Directory.Exists(output) || File.Exists(output))
                throw new RestoreStoppedException("The output folder is already there; name a new one");
            if (output.StartsWith(Path.GetFullPath(backupFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new RestoreStoppedException("The output folder must not be inside the backup folder");

            SortedDictionary<string, Listed> nights = new SortedDictionary<string, Listed>(StringComparer.Ordinal);
            Listed newest = null;
            using (RSA signing = RSA.Create())
            {
                try { signing.ImportParameters(BackupKey.ReadPublicKey(signingPublicPem)); }
                catch (Exception exception) { throw new RestoreStoppedException("The public signing key cannot be read: " + exception.Message); }

                // Every list is checked before any is believed, so what was erased comes from the newest one there is.
                string lists = Path.Combine(backupFolder, "lists");
                List<string> paths = new List<string>(Directory.Exists(lists) ? Directory.GetFiles(lists, "*.list") : new string[0]);
                string latest = Path.Combine(backupFolder, "newest.list");
                bool hasLatest = File.Exists(latest);
                if (hasLatest)
                    paths.Add(latest);
                paths.Sort(StringComparer.Ordinal);
                foreach (string path in paths)
                {
                    Listed listed = Check(path, signing);
                    if (newest == null || string.CompareOrdinal(listed.Night, newest.Night) >= 0)
                        newest = listed;
                    if (path != latest)
                        nights[listed.Night] = listed;
                }
            }

            Listed chosen = null;
            if (!string.IsNullOrEmpty(night))
                nights.TryGetValue(night, out chosen);
            else
                foreach (Listed each in nights.Values)
                    chosen = each;
            if (chosen == null)
                throw new RestoreStoppedException(string.IsNullOrEmpty(night) ? "No whole night's list is in the backup folder" : "No list for " + night + " is in the backup folder");
            say("Signature checked, restoring the night of " + chosen.Night + ", " + chosen.Files.Count + " files");

            Directory.CreateDirectory(output);
            try
            {
                foreach (string[] file in chosen.Files)
                    Unlock(backupFolder, chosen.Certificate, file, privateKey, output);
                StringBuilder erased = new StringBuilder();
                foreach (string row in newest.Erased)
                    erased.Append(row).Append('\n');
                File.WriteAllText(Path.Combine(output, "erased.txt"), erased.ToString(), new UTF8Encoding(false));
                say(chosen.Files.Count + " files match the signed list; " + newest.Erased.Count + " erased rows, as of " + newest.Night + ", are in erased.txt for the load step");
                return chosen.Files.Count;
            }
            finally
            {
                if (keep)
                    say("Kept unlocked in " + output + " as asked; delete it when done");
                else
                {
                    Directory.Delete(output, true);
                    say("The unlocked files are deleted");
                }
            }
        }

        // A list file is a signature line, then the signed text exactly. Nothing in the text is read until the signature over it checks.
        private static Listed Check(string path, RSA signing)
        {
            string name = Path.GetFileName(path);
            byte[] whole = File.ReadAllBytes(path);
            int end = Array.IndexOf(whole, (byte)'\n');
            string first = end < 0 ? "" : Encoding.ASCII.GetString(whole, 0, end);
            byte[] signature = null;
            if (first.StartsWith("signature ", StringComparison.Ordinal))
            {
                try { signature = Convert.FromBase64String(first.Substring(10)); }
                catch (FormatException) { signature = null; }
            }
            if (signature == null)
                throw new RestoreStoppedException(name + " carries no signature");
            byte[] text = new byte[whole.Length - end - 1];
            Array.Copy(whole, end + 1, text, 0, text.Length);
            if (!signing.VerifyData(text, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new RestoreStoppedException(name + " fails its signature: it was changed, or your public signing key is not the one that signed it");
            try { return Read(Encoding.UTF8.GetString(text)); }
            catch (Exception exception)
            {
                if (exception is FormatException || exception is IndexOutOfRangeException || exception is OverflowException)
                    throw new RestoreStoppedException(name + " is signed but cannot be read");
                throw;
            }
        }

        private static string After(string line, string start)
        {
            if (!line.StartsWith(start, StringComparison.Ordinal))
                throw new FormatException(start);
            return line.Substring(start.Length);
        }

        private static Listed Read(string text)
        {
            string[] lines = text.Split('\n');
            int at = 0;
            if (lines[at++] != "eve backup list 1")
                throw new FormatException("title");
            Listed listed = new Listed();
            listed.Night = After(lines[at++], "night ");
            if (lines[at].StartsWith("certificate ", StringComparison.Ordinal))
                listed.Certificate = After(lines[at++], "certificate ");
            if (!IsHex(listed.Certificate))
                throw new FormatException("certificate");
            for (int left = int.Parse(After(lines[at++], "files "), CultureInfo.InvariantCulture); left > 0; left--)
            {
                string[] file = lines[at++].Split('\t');
                if (file.Length != 3 || file[0].Length != 64 || !IsHex(file[0]) || !IsName(file[2]))
                    throw new FormatException("file");
                listed.Files.Add(file);
            }
            if (lines[at].StartsWith("erased ", StringComparison.Ordinal))
                for (int left = int.Parse(After(lines[at++], "erased "), CultureInfo.InvariantCulture); left > 0; left--)
                {
                    string[] row = lines[at++].Split(new char[] { '\t' }, 2);
                    listed.Erased.Add(row[1] + "\t" + row[0]);
                }
            return listed;
        }

        private static bool IsHex(string text)
        {
            foreach (char letter in text)
                if (!Uri.IsHexDigit(letter))
                    return false;
            return text.Length > 0;
        }

        // A table's folder of letters, one slash and one file name, so no name leaves the output folder.
        private static bool IsName(string name)
        {
            string[] parts = name.Split('/');
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0 || parts[1].Contains("..") || parts[1][0] == '.' || parts[1][parts[1].Length - 1] == '.')
                return false;
            foreach (char letter in parts[0])
                if (!(letter < 128 && char.IsLetter(letter)))
                    return false;
            foreach (char letter in parts[1])
                if (!(letter < 128 && (char.IsLetterOrDigit(letter) || letter == '.' || letter == '_' || letter == '-')))
                    return false;
            return true;
        }

        private static void Unlock(string backupFolder, string certificate, string[] file, RSA key, string output)
        {
            string sha = file[0].ToLowerInvariant(), name = file[2];
            long size = long.Parse(file[1], CultureInfo.InvariantCulture);
            string held = Path.Combine(Path.Combine(Path.Combine(backupFolder, "files"), certificate), sha);
            string[] found = Directory.Exists(held) ? Directory.GetFiles(held, "1-of-*.cms") : new string[0];
            int pieces;
            if (found.Length != 1 || !int.TryParse(Path.GetFileNameWithoutExtension(found[0]).Substring(5), out pieces) || pieces < 1)
                throw new RestoreStoppedException("Stopped at " + name + ": its locked pieces are not in the backup folder");

            string table = Path.Combine(output, name.Split('/')[0]);
            string target = Path.Combine(table, name.Split('/')[1]), unchecked_ = target + ".unchecked";
            Directory.CreateDirectory(table);
            if (File.Exists(target))
                throw new RestoreStoppedException("Stopped at " + name + ": the list names it twice");
            bool matched = false;
            try
            {
                long written = 0;
                using (SHA256 hash = SHA256.Create())
                {
                    using (FileStream into = new FileStream(unchecked_, FileMode.CreateNew))
                    {
                        for (int piece = 1; piece <= pieces; piece++)
                        {
                            byte[] plain;
                            try { plain = LockedPiece.Open(File.ReadAllBytes(Path.Combine(held, piece + "-of-" + pieces + ".cms")), key); }
                            catch (Exception exception)
                            {
                                throw new RestoreStoppedException("Stopped at " + name + ": piece " + piece + " of " + pieces + " does not open, so it is damaged or locked to another key (" + exception.Message + ")");
                            }
                            written += plain.Length;
                            if (written > size)
                                throw new RestoreStoppedException("Stopped at " + name + ": it is larger than the signed list says");
                            hash.TransformBlock(plain, 0, plain.Length, plain, 0);
                            into.Write(plain, 0, plain.Length);
                        }
                    }
                    hash.TransformFinalBlock(new byte[0], 0, 0);
                    if (written != size)
                        throw new RestoreStoppedException("Stopped at " + name + ": its size is not what the signed list says");
                    if (BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant() != sha)
                        throw new RestoreStoppedException("Stopped at " + name + ": its SHA-256 is not what the signed list says");
                }
                File.Move(unchecked_, target);
                matched = true;
            }
            finally
            {
                // What did not pass is never left behind, whatever is kept.
                if (!matched && File.Exists(unchecked_))
                    File.Delete(unchecked_);
            }
        }
    }
}
