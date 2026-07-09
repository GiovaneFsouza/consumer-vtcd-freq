using System;
using System.Globalization;

namespace ConsumerVtcdFreq.Shared
{
    public static class Utils
    {
        public static DateTime ParseTs(string tsStr)
        {
            if (string.IsNullOrWhiteSpace(tsStr))
                throw new ArgumentException("Timestamp vazio");

            string s = tsStr.TrimEnd('Z');

            // garante microsegundos
            if (!s.Contains("."))
                s += ".000000";

            // limita a 6 casas (microsegundos)
            int dotIndex = s.IndexOf('.');
            if (dotIndex >= 0)
            {
                int decimals = s.Length - dotIndex - 1;
                if (decimals > 6)
                {
                    s = s.Substring(0, dotIndex + 7);
                }
            }

            // parse
            var dt = DateTime.ParseExact(
                s,
                "yyyy-MM-ddTHH:mm:ss.ffffff",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal
            );

            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        }

        public static string FormatTs(DateTime ts)
        {
            return ts.ToUniversalTime()
                     .ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }
    }
}