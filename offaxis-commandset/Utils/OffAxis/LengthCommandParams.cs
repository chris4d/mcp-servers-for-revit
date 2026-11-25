using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RevitMCPCommandSet.Utils.OffAxis
{
    /// <summary>
    /// Shared request parsing for the Pass C commands. Kept in one place so
    /// <c>detect_length_elements</c> and <c>fix_length_elements</c> accept exactly the same
    /// vocabulary - an agent that learns one has learned the other.
    /// </summary>
    internal static class LengthCommandParams
    {
        /// <summary>Accepts a JSON array or a CSV/semicolon/space separated string of element ids.</summary>
        public static HashSet<int> ParseIntSet(JObject parameters, string name)
        {
            var result = new HashSet<int>();
            JToken token = parameters?[name];
            if (token == null) return result;

            if (token is JArray array)
            {
                foreach (JToken item in array)
                {
                    int value;
                    if (int.TryParse(item.ToString(), out value)) result.Add(value);
                }
                return result;
            }

            string text = token.ToString();
            string[] parts = text.Split(new[] { ',', ';', ' ', '\t', '[', ']' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                int value;
                if (int.TryParse(part, out value)) result.Add(value);
            }
            return result;
        }

        public static string ParseString(JObject parameters, string name)
        {
            JToken token = parameters?[name];
            if (token == null) return null;

            string text = token.ToString().Trim();
            return text.Length == 0 ? null : text;
        }

        public static LengthDatumMode ParseDatum(JObject parameters)
        {
            string text = ParseString(parameters, "datum");
            if (text == null) return LengthDatumMode.Grid;

            LengthDatumMode mode;
            if (Enum.TryParse(text, true, out mode)) return mode;

            throw new Exception("datum must be 'grid', 'origin' or 'fixedEnd'");
        }

        public static LengthRounding ParseRounding(JObject parameters)
        {
            string text = ParseString(parameters, "rounding");
            if (text == null) return LengthRounding.Nearest;

            LengthRounding rounding;
            if (Enum.TryParse(text, true, out rounding)) return rounding;

            throw new Exception("rounding must be 'nearest', 'shrink' or 'grow'");
        }

        public static LengthEndPolicy ParseEndPolicy(JObject parameters)
        {
            string text = ParseString(parameters, "endPolicy");
            if (text == null) return LengthEndPolicy.Auto;

            LengthEndPolicy policy;
            if (Enum.TryParse(text, true, out policy)) return policy;

            throw new Exception("endPolicy must be 'auto', 'p0' or 'p1'");
        }
    }
}
