using System;
using System.IO;

namespace Padline
{
    static class FileNames
    {
        // Renames a file in its folder and keeps the extension. Never overwrites. Returns an error or null.
        public static string Rename(string path, string name, out string newPath)
        {
            newPath = path;
            name = name.Trim().TrimEnd('.', ' ');
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return L.T("badName");
            if (!File.Exists(path)) return L.T("fileMissing");
            string target = Path.Combine(Path.GetDirectoryName(path), name + Path.GetExtension(path));
            if (target == path) return null;
            bool onlyCase = string.Equals(target, path, StringComparison.OrdinalIgnoreCase);
            if (!onlyCase && (File.Exists(target) || Directory.Exists(target))) return L.T("nameTaken");
            try { File.Move(path, target); }
            catch (IOException e) { return e.Message; }
            catch (UnauthorizedAccessException e) { return e.Message; }
            catch (ArgumentException) { return L.T("badName"); }
            catch (NotSupportedException) { return L.T("badName"); }
            newPath = target;
            return null;
        }
    }
}
