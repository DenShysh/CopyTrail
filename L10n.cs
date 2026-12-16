using System;
using System.Globalization;

namespace Pasteboard
{
    /// <summary>Interface language: Ukrainian or English. "auto" follows the Windows display language
    /// (Ukrainian for uk, English for everything else). Stored in settings.ini as Language=auto|uk|en.</summary>
    static class L
    {
        public static string Setting = "auto";
        public static bool En { get; private set; }
        public static CultureInfo Culture => En ? new CultureInfo("en-GB") : new CultureInfo("uk-UA");

        public static void Init(string setting)
        {
            Setting = setting == "uk" || setting == "en" ? setting : "auto";
            if (Setting == "auto")
                En = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "uk";
            else
                En = Setting == "en";
        }

        /// <summary>Ukrainian text, English text: returns the one for the current language.</summary>
        public static string T(string uk, string en) => En ? en : uk;
    }
}
