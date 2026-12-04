using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace AssetStudio
{
    /// <summary>
    /// What an exported file is named after: the asset's name (the default), its name and PathID
    /// ("name @123"), or its PathID alone. --filename_format in the CLI, "File names" in the GUI.
    /// </summary>
    public enum FileNameFormat
    {
        Name,
        Name_PathID,
        PathID,
    }

    /// <summary>
    /// Picks the output path of each exported asset. Exports run in parallel, so a
    /// File.Exists check is not enough: two assets with the same name both see the name
    /// free and write the same file. Paths handed out stay taken until the next Reset.
    /// </summary>
    public static class ExportPaths
    {
        /// <summary>The longest file or folder name Windows takes (255 UTF-16 units on NTFS), extension included.</summary>
        public const int MaxNameLength = 255;

        private static readonly object gate = new object();
        private static readonly HashSet<string> reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly char[] invalidNameChars = Path.GetInvalidFileNameChars();
        private static int skippedSameName;
        private static int skippedExisting;

        private enum Take
        {
            Done,
            TakenThisRun,
            OnDisk,
            OutsideFolder,
        }

        /// <summary>
        /// The name (without extension) an asset is exported under in the given format, made safe by
        /// FixFileName. TryReserve may still add " (n)". With Name_PathID, a name cut for length keeps its " @PathID".
        /// </summary>
        public static string FileName(string name, long pathID, FileNameFormat format, string extension = "")
        {
            extension ??= string.Empty;
            switch (format)
            {
                case FileNameFormat.Name_PathID:
                    var suffix = " @" + pathID.ToString(CultureInfo.InvariantCulture);
                    return FixFileName(name, suffix + extension) + suffix;
                case FileNameFormat.PathID:
                    return FixFileName(pathID.ToString(CultureInfo.InvariantCulture), extension);
                default:
                    return FixFileName(name, extension);
            }
        }

        /// <summary>
        /// The name (without extension) slice <paramref name="index"/> of a texture array is exported under: what
        /// <see cref="FileName"/> gives the array, then "_" and the slice's index, counted from 0 as Unity counts
        /// them (name_0, name @123_0, 123_0).
        /// </summary>
        public static string SliceFileName(string name, long pathID, FileNameFormat format, int index, string extension = "")
        {
            var suffix = "_" + index.ToString(CultureInfo.InvariantCulture);
            return FileName(name, pathID, format, suffix + (extension ?? string.Empty)) + suffix;
        }

        /// <summary>
        /// Makes name usable as a file or folder name, given the extension that will follow it ("" for a folder).
        /// Only what would fail or leave the folder is changed:
        /// - characters Windows does not take in a name (\ / : * ? " &lt; &gt; | and control characters) become '_';
        /// - a name that, with its extension, is longer than MaxNameLength is cut and ends in "~" and a hash of
        ///   the whole name, so it is the same on every run and two long names that start alike stay apart;
        /// - with no extension, a name of only dots and spaces ("", ".", "..") would be the folder itself or its
        ///   parent: each of its characters becomes '_'.
        /// Leading and trailing spaces and dots and names like CON are kept: they exported before.
        /// </summary>
        public static string FixFileName(string name, string extension = "")
        {
            extension ??= string.Empty;
            var fixedName = ReplaceInvalidChars(name ?? string.Empty);
            if (extension.Length == 0 && fixedName.Trim(' ', '.').Length == 0)
            {
                fixedName = new string('_', Math.Max(1, fixedName.Length));
            }
            return Fit(fixedName, name ?? string.Empty, extension.Length);
        }

        /// <summary>
        /// The folder, relative to the output folder, of an asset grouped by container: the container's folders,
        /// or all of it when it has no extension, once stripPrefix is taken off its start (see StripPrefix).
        /// "/" and "\" both separate folders. Each folder name loses the characters Windows does not take
        /// (a ':' made the export fail) and is cut to MaxNameLength; empty names and "." are left out, as Windows
        /// leaves them out; ".." goes up a folder as before, but never above the output folder, and a rooted
        /// container ("/x", "C:/x") stays inside it. "" is the output folder itself.
        /// </summary>
        public static string ContainerFolder(string container, string stripPrefix = null)
        {
            container = StripPrefix(container ?? string.Empty, stripPrefix);
            var parts = container.Split('/', '\\');
            return SafeRelativePath(parts, Path.HasExtension(container) ? parts.Length - 1 : parts.Length);
        }

        /// <summary>
        /// path (a path read from a file, such as a bundle's inner file) made a relative path that stays inside
        /// the folder it is combined with, each of its names made safe as ContainerFolder makes them.
        /// </summary>
        public static string SafeRelativePath(string path)
        {
            var parts = (path ?? string.Empty).Split('/', '\\');
            return SafeRelativePath(parts, parts.Length);
        }

        private static string SafeRelativePath(string[] parts, int count)
        {
            var kept = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var part = parts[i];
                if (part.Length == 0 || part == ".")
                {
                    continue;
                }
                if (part == "..")
                {
                    if (kept.Count > 0)
                    {
                        kept.RemoveAt(kept.Count - 1);
                    }
                    continue;
                }
                kept.Add(Fit(ReplaceInvalidChars(part), part, 0));
            }
            return string.Join(Path.DirectorySeparatorChar, kept);
        }

        /// <summary>
        /// container without prefix at its start, for --strip_prefix. "/" and "\" are alike and case is ignored,
        /// and only whole folder names count: "assets/art" (or "Assets\Art\") turns "assets/art/cards/x.png" into
        /// "cards/x.png" and leaves "assets/artwork/x.png" alone. A container that does not start with prefix is
        /// returned whole.
        /// </summary>
        public static string StripPrefix(string container, string prefix)
        {
            container ??= string.Empty;
            if (string.IsNullOrEmpty(prefix))
            {
                return container;
            }
            var start = prefix.Replace('\\', '/').TrimEnd('/');
            if (start.Length == 0 || container.Length < start.Length)
            {
                return container;
            }
            var path = container.Replace('\\', '/');
            if (!path.StartsWith(start, StringComparison.OrdinalIgnoreCase))
            {
                return container;
            }
            if (path.Length == start.Length)
            {
                return string.Empty;
            }
            return path[start.Length] == '/' ? container.Substring(start.Length + 1) : container;
        }

        /// <summary>
        /// The extension a TextAsset is written with. With restoreExtensionName (the default) and a container,
        /// the container's extension, as before. A container without one used to give a file without one: the
        /// file is then the name alone when the name has an extension of its own (as before), and name.txt when
        /// it has none. Without a container or without restoreExtensionName, ".txt".
        /// </summary>
        public static string TextAssetExtension(string name, string container, bool restoreExtensionName)
        {
            if (!restoreExtensionName || string.IsNullOrEmpty(container))
            {
                return ".txt";
            }
            var extension = Path.GetExtension(container);
            if (!string.IsNullOrEmpty(extension))
            {
                return extension;
            }
            return Path.HasExtension(name) ? string.Empty : ".txt";
        }

        /// <summary>Whether path is folder or inside it, once both are made full paths.</summary>
        public static bool IsInside(string folder, string path)
        {
            var root = Path.GetFullPath(folder);
            if (!Path.EndsInDirectorySeparator(root))
            {
                root += Path.DirectorySeparatorChar;
            }
            var full = Path.GetFullPath(path);
            if (!Path.EndsInDirectorySeparator(full))
            {
                full += Path.DirectorySeparatorChar;
            }
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        private static string ReplaceInvalidChars(string name)
        {
            if (name.IndexOfAny(invalidNameChars) < 0)
            {
                return name;
            }
            var chars = name.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalidNameChars, chars[i]) >= 0)
                {
                    chars[i] = '_';
                }
            }
            return new string(chars);
        }

        // Cuts name so that it and the reservedAfter characters that follow it (" (n)", extension) fit in
        // MaxNameLength, ending it in "~" and a hash of the whole name.
        private static string Fit(string name, string wholeName, int reservedAfter)
        {
            var room = MaxNameLength - reservedAfter;
            if (name.Length <= room)
            {
                return name;
            }
            var hash = "~" + Fnv1a(wholeName).ToString("x8", CultureInfo.InvariantCulture);
            var keep = Math.Max(0, room - hash.Length);
            if (keep > 0 && char.IsHighSurrogate(name[keep - 1]))
            {
                keep--;
            }
            return name.Substring(0, keep) + hash;
        }

        // Stable across runs and machines, unlike string.GetHashCode
        private static uint Fnv1a(string text)
        {
            var hash = 2166136261u;
            foreach (var c in text)
            {
                hash = (hash ^ c) * 16777619u;
            }
            return hash;
        }

        /// <summary>Forget the paths handed out and the skip counts; call at the start of each export run.</summary>
        public static void Reset()
        {
            lock (gate)
            {
                reserved.Clear();
                skippedSameName = 0;
                skippedExisting = 0;
            }
        }

        /// <summary>
        /// Assets skipped since the last Reset: SameName, because another asset of this run took the
        /// name; Existing, because a file or folder of that name was already in the output folder.
        /// </summary>
        public static (int SameName, int Existing) SkipCounts
        {
            get
            {
                lock (gate)
                {
                    return (skippedSameName, skippedExisting);
                }
            }
        }

        public static bool TryReserve(string dir, string name, string extension, bool allowDuplicates, out string fullPath)
        {
            return TryReserve(dir, name, extension, allowDuplicates, false, out fullPath);
        }

        /// <summary>
        /// Takes dir/name+extension if this run has not handed it out and nothing is there; with
        /// allowDuplicates the first free "name (n)+extension", n from 1. With overwrite, what an
        /// earlier run left there counts as free and is replaced, but a path this run handed out never
        /// is. Returns false when the name is taken and duplicates are not allowed (the asset is
        /// skipped, and counted in SkipCounts). An empty extension reserves a folder name.
        /// </summary>
        public static bool TryReserve(string dir, string name, string extension, bool allowDuplicates, bool overwrite, out string fullPath)
        {
            return TryReserve(dir, name, extension, allowDuplicates, overwrite, string.IsNullOrEmpty(extension), out fullPath);
        }

        /// <summary>
        /// As above, with folder saying whether a folder or a file is reserved, so that a file without an
        /// extension is reserved as a file. name should come from FileName or FixFileName: a path that would
        /// not be directly in dir (a name such as "..") is refused, logged, and not counted in SkipCounts.
        /// Characters Windows does not take in an extension become '_', and " (n)" shortens a name that
        /// would otherwise be longer than MaxNameLength.
        /// </summary>
        public static bool TryReserve(string dir, string name, string extension, bool allowDuplicates, bool overwrite, bool folder, out string fullPath)
        {
            extension = ReplaceInvalidChars(extension ?? string.Empty);
            name ??= string.Empty;
            var dirKey = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
            Take first;
            lock (gate)
            {
                fullPath = Path.Combine(dir, name + extension);
                first = TryTake(dirKey, fullPath, folder, overwrite);
                if (first == Take.Done)
                {
                    return true;
                }
                if (allowDuplicates && first != Take.OutsideFolder)
                {
                    for (var i = 1; i < int.MaxValue; i++)
                    {
                        var number = $" ({i})";
                        fullPath = Path.Combine(dir, Fit(name, name, number.Length + extension.Length) + number + extension);
                        if (TryTake(dirKey, fullPath, folder, overwrite) == Take.Done)
                        {
                            return true;
                        }
                    }
                }
                if (first == Take.TakenThisRun)
                {
                    skippedSameName++;
                }
                else if (first == Take.OnDisk)
                {
                    skippedExisting++;
                }
            }
            if (first == Take.OutsideFolder)
            {
                Logger.Warning($"Not exported: \"{name}{extension}\" would not be a file in \"{dir}\"");
            }
            return false;
        }

        // Called under gate. A file is only ever replaced by a file and a folder written into as a
        // folder: a file never takes the place of a folder, nor a folder of a file.
        private static Take TryTake(string dirKey, string path, bool folder, bool overwrite)
        {
            var key = Path.GetFullPath(path);
            // "..." comes back as the folder itself with a trailing separator: trim it, or it passes as a child
            if (!string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(key)), dirKey, StringComparison.OrdinalIgnoreCase))
            {
                return Take.OutsideFolder;
            }
            if (reserved.Contains(key))
            {
                return Take.TakenThisRun;
            }
            var sameKind = folder ? Directory.Exists(key) : File.Exists(key);
            var otherKind = folder ? File.Exists(key) : Directory.Exists(key);
            if (otherKind || (sameKind && !overwrite))
            {
                return Take.OnDisk;
            }
            reserved.Add(key);
            return Take.Done;
        }

        /// <summary>
        /// The line shown after an export: how many assets were written, and why the rest were not.
        /// The counts are those of this export (SkipCounts now, less SkipCounts when it started).
        /// sameNameHint and existingHint say which option exports those assets after all.
        /// </summary>
        public static string Summary(int toExportCount, int exportedCount, int sameName, int existing, string sameNameHint, string existingHint)
        {
            var text = exportedCount == 0 ? "Nothing exported." : $"Finished exporting {Assets(exportedCount)}.";
            var skipped = toExportCount - exportedCount;
            if (skipped <= 0)
            {
                return text;
            }

            sameName = Math.Min(sameName, skipped);
            existing = Math.Min(existing, skipped - sameName);
            var other = skipped - sameName - existing;
            var reasons = new List<string>();
            if (sameName > 0)
            {
                reasons.Add($"{sameName} had the same name as another exported asset ({sameNameHint})");
            }
            if (existing > 0)
            {
                reasons.Add($"{existing} would have replaced a file already in the output folder ({existingHint})");
            }
            if (other > 0)
            {
                reasons.Add($"{other} had nothing to export or failed (errors are in the log)");
            }
            return $"{text} {Assets(skipped)} skipped: {string.Join("; ", reasons)}.";
        }

        private static string Assets(int count) => count == 1 ? "1 asset" : $"{count} assets";
    }
}
