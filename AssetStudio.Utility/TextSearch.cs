using System;
using System.Text.RegularExpressions;

namespace AssetStudio
{
    /// <summary>
    /// What the GUI's search boxes match: a case-insensitive regex anywhere in the text, or with exact, the whole
    /// text, any case, taken literally (no regex).
    /// </summary>
    public sealed class TextSearch
    {
        private readonly Regex regex;
        private readonly string exact;

        private TextSearch(Regex regex, string exact)
        {
            this.regex = regex;
            this.exact = exact;
        }

        /// <summary>
        /// The search for <paramref name="pattern"/>, or false with the reason when it is not a valid regex.
        /// An exact search is always valid.
        /// </summary>
        public static bool TryCreate(string pattern, bool exact, out TextSearch search, out string error)
        {
            search = null;
            error = null;
            pattern ??= string.Empty;
            if (exact)
            {
                search = new TextSearch(null, pattern);
                return true;
            }
            try
            {
                search = new TextSearch(new Regex(pattern, RegexOptions.IgnoreCase), null);
                return true;
            }
            catch (ArgumentException e)
            {
                error = e.Message;
                return false;
            }
        }

        public bool IsMatch(string text)
        {
            text ??= string.Empty;
            return regex != null ? regex.IsMatch(text) : string.Equals(text, exact, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether an item whose columns read <paramref name="texts"/> stays in a filtered list: when one of them
        /// matches, or with <paramref name="exclude"/>, when none does.
        /// </summary>
        public bool Keeps(bool exclude, params string[] texts)
        {
            var matched = false;
            foreach (var text in texts)
            {
                if (IsMatch(text))
                {
                    matched = true;
                    break;
                }
            }
            return matched != exclude;
        }
    }
}
