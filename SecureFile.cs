using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LiteBrowser
{
    // Хранение JSON-файлов браузера в зашифрованном виде (Windows DPAPI, привязка к учётной записи Windows).
    // Старые открытые файлы читаются как раньше и при первом чтении сразу перезаписываются зашифрованными.
    public static class SecureFile
    {
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("LBENC1");
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("LiteBrowser.data.v1");

        static bool IsEncrypted(byte[] d)
        {
            if (d.Length < Magic.Length) return false;
            for (int i = 0; i < Magic.Length; i++)
                if (d[i] != Magic[i]) return false;
            return true;
        }

        public static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Entropy, DataProtectionScope.CurrentUser);
            byte[] all = new byte[Magic.Length + enc.Length];
            Buffer.BlockCopy(Magic, 0, all, 0, Magic.Length);
            Buffer.BlockCopy(enc, 0, all, Magic.Length, enc.Length);

            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, all);
            File.Move(tmp, path, true);
        }

        public static string Read(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            if (IsEncrypted(data))
            {
                byte[] plain = ProtectedData.Unprotect(data[Magic.Length..], Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }

            string text = Encoding.UTF8.GetString(data).TrimStart('\uFEFF');
            try { Write(path, text); } catch { }   // миграция: открытый файл заменяется зашифрованным
            return text;
        }
    }
}
