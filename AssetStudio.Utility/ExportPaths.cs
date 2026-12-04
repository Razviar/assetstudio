using System;
using System.Collections.Generic;
using System.IO;

namespace AssetStudio
{
    /// <summary>
    /// Picks the output path of each exported asset. Exports run in parallel, so a
    /// File.Exists check is not enough: two assets with the same name both see the name
    /// free and write the same file. Paths handed out stay taken until the next Reset.
    /// </summary>
    public static class ExportPaths
    {
        private static readonly object gate = new object();
        private static readonly HashSet<string> reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static int skippedSameName;
        private static int skippedExisting;

        private enum Take
        {
            Done,
            TakenThisRun,
            OnDisk,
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
            var folder = string.IsNullOrEmpty(extension);
            lock (gate)
            {
                fullPath = Path.Combine(dir, name + extension);
                var first = TryTake(fullPath, folder, overwrite);
                if (first == Take.Done)
                {
                    return true;
                }
                if (allowDuplicates)
                {
                    for (var i = 1; i < int.MaxValue; i++)
                    {
                        fullPath = Path.Combine(dir, $"{name} ({i}){extension}");
                        if (TryTake(fullPath, folder, overwrite) == Take.Done)
                        {
                            return true;
                        }
                    }
                }
                if (first == Take.TakenThisRun)
                {
                    skippedSameName++;
                }
                else
                {
                    skippedExisting++;
                }
                return false;
            }
        }

        // Called under gate. A file is only ever replaced by a file and a folder written into as a
        // folder: a file never takes the place of a folder, nor a folder of a file.
        private static Take TryTake(string path, bool folder, bool overwrite)
        {
            var key = Path.GetFullPath(path);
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
