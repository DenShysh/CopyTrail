import Foundation

/// Interface language: Ukrainian or English. "auto" follows macOS (Ukrainian for uk, English for everything else).
enum L {
    static private(set) var en = true

    static func load(_ setting: String) {
        switch setting {
        case "uk": en = false
        case "en": en = true
        default: en = !(Locale.preferredLanguages.first ?? "en").hasPrefix("uk")
        }
    }

    static var locale: Locale { Locale(identifier: en ? "en_GB" : "uk_UA") }

    /// Ukrainian text, English text: returns the one for the current language.
    static func t(_ uk: String, _ en: String) -> String { L.en ? en : uk }
}
