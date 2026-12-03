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

        /// <summary>Forget the paths handed out; call at the start of each export run.</summary>
        public static void Reset()
        {
            lock (gate)
            {
                reserved.Clear();
            }
        }

        /// <summary>
        /// Takes dir/name+extension if nothing is there; with allowDuplicates the first free
        /// "name (n)+extension", n from 1. Returns false when the name is taken and duplicates
        /// are not allowed (the asset is skipped). An empty extension reserves a folder name.
        /// </summary>
        public static bool TryReserve(string dir, string name, string extension, bool allowDuplicates, out string fullPath)
        {
            lock (gate)
            {
                fullPath = Path.Combine(dir, name + extension);
                if (TryTake(fullPath))
                {
                    return true;
                }
                if (allowDuplicates)
                {
                    for (var i = 1; i < int.MaxValue; i++)
                    {
                        fullPath = Path.Combine(dir, $"{name} ({i}){extension}");
                        if (TryTake(fullPath))
                        {
                            return true;
                        }
                    }
                }
                return false;
            }
        }

        // Called under gate
        private static bool TryTake(string path)
        {
            var key = Path.GetFullPath(path);
            if (reserved.Contains(key) || File.Exists(key) || Directory.Exists(key))
            {
                return false;
            }
            reserved.Add(key);
            return true;
        }
    }
}
