import Foundation

enum ClipKind: String, Codable { case text, image, files }

struct Clip: Codable, Identifiable {
    var id = UUID()
    var kind: ClipKind
    var text = ""        // text, or file paths separated by new lines
    var app = ""         // name of the app it was copied from
    var url = ""         // web page it was copied from, if the browser tells
    var imageFile = ""   // file name inside the images folder
    var width = 0, height = 0
    var hash = ""        // image content hash (for de-duplication)
    var time = Date()
    var used = false     // was copied back from CopyTrail at least once (shown bold)
    var html = ""
    var rtf: Data?
    var title: String?   // window title, only with the option on; optional so that older history files still load
    var pinnedAt: Date?  // pinned entries are shown on top in this order; optional for the same reason

    var hasFormatting: Bool { !html.isEmpty || rtf != nil }
    var paths: [String] { text.split(separator: "\n").map(String.init) }

    /// The row's main line.
    var oneLine: String {
        switch kind {
        case .image: return L.t("Зображення", "Image") + " \(width)×\(height)"
        case .files: return paths.map { ($0 as NSString).lastPathComponent }.joined(separator: "  |  ")
        case .text: return text.prefix(400).split(whereSeparator: \.isWhitespace).joined(separator: " ")
        }
    }

    /// Where it was copied from: link, folder or app.
    var source: String {
        if !url.isEmpty { return url }
        if kind == .files, let first = paths.first { return (first as NSString).deletingLastPathComponent }
        guard let title, !title.isEmpty else { return app }
        // window titles often already contain the app name
        return app.isEmpty || title.localizedCaseInsensitiveContains(app) ? title : "\(app) · \(title)"
    }

    /// A single-line link or path: shown in the Links tab.
    var isLink: Bool {
        if kind == .files { return true }
        guard kind == .text else { return false }
        let t = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard (3...2048).contains(t.count), !t.contains(where: \.isNewline) else { return false }
        if t.hasPrefix("~/") || t.range(of: #"^/[^/\s][^/]*/"#, options: .regularExpression) != nil { return true }
        guard !t.contains(where: \.isWhitespace) else { return false }
        return t.range(of: #"^([a-z][a-z0-9+.-]*://\S|mailto:\S|www\.\S+\.\S)"#, options: [.regularExpression, .caseInsensitive]) != nil
    }

    func matches(_ q: String) -> Bool {
        [text, url, app, title ?? ""].contains { $0.range(of: q, options: .caseInsensitive) != nil }
    }

    func isSame(as o: Clip) -> Bool {
        guard kind == o.kind else { return false }
        return kind == .image ? hash == o.hash : text == o.text
    }
}

/// History on disk: history.plist plus an images folder, readable only by this user account.
@MainActor
final class Store {
    static let maxItems = 500

    let dir: URL
    var imagesDir: URL { dir.appendingPathComponent("images", isDirectory: true) }
    private var historyURL: URL { dir.appendingPathComponent("history.plist") }
    private(set) var history: [Clip] = []   // oldest first
    private let writer = DispatchQueue(label: "CopyTrail.store")

    init(dir: URL) {
        self.dir = dir
        let fm = FileManager.default
        try? fm.createDirectory(at: imagesDir, withIntermediateDirectories: true)
        for d in [dir, imagesDir] { try? fm.setAttributes([.posixPermissions: 0o700], ofItemAtPath: d.path) }
        load()
    }

    static var defaultDir: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("CopyTrail", isDirectory: true)
    }

    func imageURL(_ c: Clip) -> URL { imagesDir.appendingPathComponent(c.imageFile) }

    private func load() {
        guard let data = try? Data(contentsOf: historyURL) else { return }
        do {
            history = try PropertyListDecoder().decode([Clip].self, from: data)
                .filter { $0.kind != .image || FileManager.default.fileExists(atPath: imageURL($0).path) }
        } catch {
            // damaged file: keep a copy for inspection and start fresh
            let bad = historyURL.appendingPathExtension("bad")
            try? FileManager.default.removeItem(at: bad)
            try? FileManager.default.moveItem(at: historyURL, to: bad)
        }
    }

    private func save() {
        let snapshot = history, url = historyURL
        writer.async {
            let enc = PropertyListEncoder()
            enc.outputFormat = .binary
            guard let data = try? enc.encode(snapshot) else { return }
            try? data.write(to: url, options: .atomic)
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
        }
    }

    /// Waits until everything is on disk (before quitting).
    func flush() { writer.sync {} }

    /// Adds a clip to the end of history, removing an identical older entry.
    func add(_ clip: Clip, imageData: Data? = nil) {
        var c = clip
        if let i = history.firstIndex(where: { $0.isSame(as: c) }) {
            let old = history.remove(at: i)
            c.used = c.used || old.used
            c.pinnedAt = old.pinnedAt
            c.imageFile = old.imageFile
        } else if let imageData {
            c.imageFile = c.id.uuidString + ".png"
            do {
                try imageData.write(to: imageURL(c), options: .atomic)
                try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: imageURL(c).path)
            } catch { return }
        }
        history.append(c)
        // pinned entries don't count towards the limit and are never pushed out by it
        while history.lazy.filter({ $0.pinnedAt == nil }).count > Self.maxItems, let i = history.firstIndex(where: { $0.pinnedAt == nil }) {
            deleteImage(history.remove(at: i))
        }
        save()
    }

    /// Pins or unpins. An entry keeps its place in time, so after unpinning it is back under its day.
    func setPinned(_ ids: [UUID], _ pinned: Bool) {
        var at = Date()
        for id in ids {
            guard let i = history.firstIndex(where: { $0.id == id }), (history[i].pinnedAt != nil) != pinned else { continue }
            history[i].pinnedAt = pinned ? at : nil
            at += 0.001   // several pinned at once keep their order
        }
        save()
    }

    /// Copied back from the list: becomes the newest entry.
    func markUsed(_ ids: [UUID]) {
        for id in ids {
            guard let i = history.firstIndex(where: { $0.id == id }) else { continue }
            var c = history.remove(at: i)
            c.time = Date()
            c.used = true
            history.append(c)
        }
        save()
    }

    func remove(_ ids: Set<UUID>) {
        history.filter { ids.contains($0.id) }.forEach(deleteImage)
        history.removeAll { ids.contains($0.id) }
        save()
    }

    /// Deletes everything except pinned entries.
    func clear() { remove(Set(history.filter { $0.pinnedAt == nil }.map(\.id))) }

    private func deleteImage(_ c: Clip) {
        if c.kind == .image, !c.imageFile.isEmpty { try? FileManager.default.removeItem(at: imageURL(c)) }
    }
}
