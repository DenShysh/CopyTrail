import AppKit
import Carbon.HIToolbox

/// HTML helpers for the editor and for copying several items together.
enum RichText {
    static func escape(_ s: String) -> String {
        s.replacingOccurrences(of: "&", with: "&amp;")
            .replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;")
    }

    private static func replace(_ s: String, _ pattern: String, _ with: String) -> String {
        guard let re = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive, .dotMatchesLineSeparators]) else { return s }
        return re.stringByReplacingMatches(in: s, range: NSRange(s.startIndex..., in: s), withTemplate: with)
    }

    /// The copied part of a page (between the fragment markers, or the body).
    static func fragment(_ html: String) -> String {
        if let a = html.range(of: "<!--StartFragment-->"), let b = html.range(of: "<!--EndFragment-->"), a.upperBound <= b.lowerBound {
            return String(html[a.upperBound..<b.lowerBound])
        }
        if let a = html.range(of: "<body[^>]*>", options: [.regularExpression, .caseInsensitive]) {
            let end = html.range(of: "</body>", options: [.caseInsensitive, .backwards])?.lowerBound ?? html.endIndex
            if a.upperBound <= end { return String(html[a.upperBound..<end]) }
        }
        return html
    }

    /// Nothing that could run or load from the internet: no scripts, frames, plugins, pictures, styles or remote links to resources.
    static func sanitize(_ html: String) -> String {
        var s = html
        s = replace(s, #"<(script|style|iframe|object|video|audio|svg|picture|frameset)\b.*?</\1\s*>"#, "")
        s = replace(s, #"</?(script|style|iframe|object|embed|frame|frameset|meta|link|base|form|input|img|image|video|audio|source|track|svg|picture)\b[^>]*>?"#, "")
        s = replace(s, #"\s(on\w+|background|src|srcset|poster)\s*=\s*("[^"]*"|'[^']*'|[^\s>]+)"#, "")
        s = replace(s, #"(url|image|image-set|src)\s*\([^)]*\)?"#, "none")
        s = replace(s, #"@import[^;"'>]*("[^"]*"|'[^']*')?;?"#, "")
        return s
    }

    /// The formatted text of a clip, for the editor.
    @MainActor
    static func attributed(_ c: Clip) -> NSAttributedString {
        let plain = NSAttributedString(string: c.text, attributes: [.font: NSFont.systemFont(ofSize: 14), .foregroundColor: NSColor.textColor])
        if !c.html.isEmpty {
            let page = "<html><head><meta charset=\"utf-8\"><style>body{font-family:-apple-system,'Helvetica Neue';font-size:14px}</style></head><body>"
                + sanitize(fragment(c.html)) + "</body></html>"
            if let a = NSAttributedString(html: Data(page.utf8), options: [.characterEncoding: String.Encoding.utf8.rawValue], documentAttributes: nil),
               a.length > 0 { return a }
        }
        if let rtf = c.rtf, let a = NSAttributedString(rtf: rtf, documentAttributes: nil), a.length > 0 { return a }
        return plain
    }
}

enum TextTool { case layout, upper, lower, sentence }

/// Case changes and the "typed in the wrong keyboard layout" fix. Works run by run, so formatting stays.
enum TextTools {
    static func apply(_ tool: TextTool, to source: NSAttributedString, after before: String = "", maps: KeyboardMaps = .installed()) -> NSAttributedString {
        let toCyrillic = maps.shouldGoCyrillic(source.string)
        let prev = before.trimmingCharacters(in: .whitespacesAndNewlines).last
        var capNext = prev == nil || ".!?…".contains(prev!) || before.last?.isNewline == true
        var sentenceEnd = false

        let out = NSMutableAttributedString()
        source.enumerateAttributes(in: NSRange(location: 0, length: source.length)) { attrs, range, _ in
            let run = (source.string as NSString).substring(with: range)
            var res = ""
            switch tool {
            case .upper: res = run.uppercased()
            case .lower: res = run.lowercased()
            case .layout: res = maps.convert(run, toCyrillic: toCyrillic)
            case .sentence:
                for ch in run {
                    if ch.isNewline || (sentenceEnd && ch.isWhitespace) { capNext = true }
                    if ".!?…".contains(ch) { sentenceEnd = true } else if ch.isLetter || ch.isNumber || ch.isWhitespace { sentenceEnd = false }
                    if ch.isLetter {
                        res += capNext ? ch.uppercased() : ch.lowercased()
                        capNext = false
                    } else { res.append(ch) }
                }
            }
            out.append(NSAttributedString(string: res, attributes: attrs))
        }
        return out
    }
}

/// "Wrong keyboard layout" maps built from the layouts turned on in macOS, so the fix works for any Cyrillic language.
/// Each pair is the same physical key in the Latin layout and in a Cyrillic one.
struct KeyboardMaps {
    var toCyrillic: [Character: Character] = [:]
    var toLatin: [Character: Character] = [:]

    static func isCyrillic(_ c: Character) -> Bool { c.unicodeScalars.first.map { (0x400...0x4FF).contains($0.value) } ?? false }
    static func isLatin(_ c: Character) -> Bool { c.isASCII && c.isLetter }

    func shouldGoCyrillic(_ s: String) -> Bool {
        s.reduce(0) { $0 + (Self.isLatin($1) ? 1 : Self.isCyrillic($1) ? -1 : 0) } >= 0
    }

    func convert(_ s: String, toCyrillic cyr: Bool) -> String {
        let map = cyr ? toCyrillic : toLatin
        return String(s.map { map[$0] ?? $0 })
    }

    /// Used when no Cyrillic layout is turned on: US and Ukrainian.
    static let builtIn: KeyboardMaps = {
        let en = Array(#"qwertyuiop[]asdfghjkl;'zxcvbnm,./`QWERTYUIOP{}ASDFGHJKL:"ZXCVBNM<>?~@#$^&\|"#)
        let ua = Array(#"йцукенгшщзхїфівапролджєячсмитьбю.'ЙЦУКЕНГШЩЗХЇФІВАПРОЛДЖЄЯЧСМИТЬБЮ,₴"№;:?ґҐ"#)
        var m = KeyboardMaps()
        for (a, b) in zip(en, ua) {
            m.toCyrillic[a] = b
            if m.toLatin[b] == nil { m.toLatin[b] = a }
        }
        for (a, b) in zip("ыъэёЫЪЭЁ", #"s]'`S}"~"#) { m.toLatin[a] = b }
        return m
    }()

    static func installed() -> KeyboardMaps {
        let filter = [kTISPropertyInputSourceType as String: kTISTypeKeyboardLayout as String] as CFDictionary
        let sources = TISCreateInputSourceList(filter, false)?.takeRetainedValue() as? [TISInputSource] ?? []
        var latin: [Character?]?, cyrillic: [[Character?]] = []
        for s in sources {
            guard let chars = keys(of: s), let q = chars[0] else { continue }
            if isCyrillic(q) { cyrillic.append(chars) } else if latin == nil, isLatin(q) { latin = chars }
        }
        guard let latin, !cyrillic.isEmpty else { return builtIn }
        var m = KeyboardMaps()
        for (n, layout) in cyrillic.enumerated() {
            for (a, b) in zip(latin, layout) {
                guard let a, let b, a != b else { continue }
                if n == 0, m.toCyrillic[a] == nil { m.toCyrillic[a] = b }
                if m.toLatin[b] == nil { m.toLatin[b] = a }
            }
        }
        return m
    }

    /// Physical keys: Q first (it tells the alphabet), then letters, digits and punctuation.
    private static let codes: [Int] = [
        kVK_ANSI_Q, kVK_ANSI_W, kVK_ANSI_E, kVK_ANSI_R, kVK_ANSI_T, kVK_ANSI_Y, kVK_ANSI_U, kVK_ANSI_I, kVK_ANSI_O, kVK_ANSI_P,
        kVK_ANSI_LeftBracket, kVK_ANSI_RightBracket,
        kVK_ANSI_A, kVK_ANSI_S, kVK_ANSI_D, kVK_ANSI_F, kVK_ANSI_G, kVK_ANSI_H, kVK_ANSI_J, kVK_ANSI_K, kVK_ANSI_L,
        kVK_ANSI_Semicolon, kVK_ANSI_Quote, kVK_ANSI_Backslash,
        kVK_ANSI_Z, kVK_ANSI_X, kVK_ANSI_C, kVK_ANSI_V, kVK_ANSI_B, kVK_ANSI_N, kVK_ANSI_M, kVK_ANSI_Comma, kVK_ANSI_Period, kVK_ANSI_Slash,
        kVK_ANSI_Grave, kVK_ANSI_1, kVK_ANSI_2, kVK_ANSI_3, kVK_ANSI_4, kVK_ANSI_5, kVK_ANSI_6, kVK_ANSI_7, kVK_ANSI_8, kVK_ANSI_9, kVK_ANSI_0,
        kVK_ANSI_Minus, kVK_ANSI_Equal,
    ]

    private static func keys(of source: TISInputSource) -> [Character?]? {
        guard let p = TISGetInputSourceProperty(source, kTISPropertyUnicodeKeyLayoutData) else { return nil }
        let data = Unmanaged<CFData>.fromOpaque(p).takeUnretainedValue() as Data
        return [false, true].flatMap { shift in codes.map { character(UInt16($0), shift: shift, layout: data) } }
    }

    static func character(_ code: UInt16, shift: Bool, layout: Data) -> Character? {
        layout.withUnsafeBytes { raw -> Character? in
            guard let base = raw.bindMemory(to: UCKeyboardLayout.self).baseAddress else { return nil }
            var dead: UInt32 = 0, len = 0
            var buf = [UniChar](repeating: 0, count: 4)
            let err = UCKeyTranslate(base, code, UInt16(kUCKeyActionDown), shift ? UInt32(shiftKey >> 8) : 0, UInt32(LMGetKbdType()),
                                     OptionBits(kUCKeyTranslateNoDeadKeysMask), &dead, buf.count, &len, &buf)
            guard err == noErr, len == 1, buf[0] > 32 else { return nil }
            return String(utf16CodeUnits: buf, count: 1).first
        }
    }

    /// Name of a key on the current Latin layout, for showing the hotkey.
    static func label(_ code: UInt16) -> String {
        guard let s = TISCopyCurrentASCIICapableKeyboardLayoutInputSource()?.takeRetainedValue(),
              let p = TISGetInputSourceProperty(s, kTISPropertyUnicodeKeyLayoutData) else { return "?" }
        let data = Unmanaged<CFData>.fromOpaque(p).takeUnretainedValue() as Data
        return character(code, shift: false, layout: data).map { String($0).uppercased() } ?? "?"
    }
}
