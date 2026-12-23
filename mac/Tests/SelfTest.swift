import AppKit
import Carbon.HIToolbox

/// Runs the real app code against a private pasteboard and a temporary folder, then takes screenshots.
@main
enum SelfTest {
    @MainActor static var failed = 0

    @MainActor static func check(_ ok: Bool, _ what: String, line: Int = #line) {
        print(ok ? "ok    \(what)" : "FAIL  \(what) (line \(line))")
        if !ok { failed += 1 }
    }

    @MainActor static func pump(_ s: TimeInterval = 0.3) { RunLoop.main.run(until: Date(timeIntervalSinceNow: s)) }

    final class Actions: PopupDelegate {
        var edited: Clip?
        func popupEdit(_ c: Clip) { edited = c }
        func popupMenu() -> NSMenu { NSMenu() }
    }

    @MainActor static func key(_ code: Int, _ mods: NSEvent.ModifierFlags = [], _ ch: String = "") -> NSEvent {
        NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: mods, timestamp: 0, windowNumber: 0, context: nil,
                         characters: ch, charactersIgnoringModifiers: ch, isARepeat: false, keyCode: UInt16(code))!
    }

    @MainActor static func png(_ w: Int, _ h: Int, _ color: NSColor) -> Data {
        let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: w, pixelsHigh: h, bitsPerSample: 8, samplesPerPixel: 4,
                                   hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
        NSGradient(starting: color, ending: .white)!.draw(in: NSRect(x: 0, y: 0, width: w, height: h), angle: 45)
        NSGraphicsContext.current = nil
        return rep.representation(using: .png, properties: [:])!
    }

    /// The real window from the screen when possible, otherwise the views drawn into a bitmap.
    @MainActor static func shot(_ w: NSWindow, _ file: URL) {
        pump(0.6)
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
        p.arguments = ["-x", "-o", "-l\(w.windowNumber)", file.path]
        try? p.run()
        p.waitUntilExit()
        if !FileManager.default.fileExists(atPath: file.path), let v = w.contentView, let r = v.bitmapImageRepForCachingDisplay(in: v.bounds) {
            print("note: drawing \(file.lastPathComponent) without the window server")
            v.cacheDisplay(in: v.bounds, to: r)
            try? r.representation(using: .png, properties: [:])!.write(to: file)
        }
    }

    @MainActor static func main() {
        let out = URL(fileURLWithPath: CommandLine.arguments[1])
        let app = NSApplication.shared
        app.setActivationPolicy(.accessory)
        app.applicationIconImage = NSImage(contentsOf: out.appendingPathComponent("icon.png"))
        app.finishLaunching()
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("copytrail-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: dir) }
        L.load("uk")

        // ---------- recording ----------
        let pb = NSPasteboard(name: .init("app.bazhanka.copytrail.test"))
        let store = Store(dir: dir)
        let clip = Clipboard(store: store, pasteboard: pb)
        func put(_ items: [NSPasteboard.PasteboardType: Data]) {
            pb.clearContents()
            let i = NSPasteboardItem()
            for (t, d) in items { i.setData(d, forType: t) }
            pb.writeObjects([i])
            clip.poll()
        }
        put([.string: Data("Привіт".utf8)])
        check(store.history.map(\.text) == ["Привіт"], "records text")
        put([.string: Data("secret".utf8), .init("org.nspasteboard.ConcealedType"): Data()])
        check(store.history.count == 1, "skips passwords")
        put([.string: Data("  \n ".utf8)])
        check(store.history.count == 1, "skips blank text")
        put([.string: Data("жирний".utf8), .html: Data("<b>жирний</b>".utf8), .init("org.chromium.source-url"): Data("https://example.com/page".utf8)])
        check(store.history.last?.url == "https://example.com/page" && store.history.last?.html == "<b>жирний</b>", "keeps formatting and page address")
        let pic = png(640, 400, .systemBlue)
        put([.png: pic, .string: Data("https://example.com/a.png".utf8)])
        check(store.history.last?.kind == .image && store.history.last?.width == 640, "records a picture")
        put([.png: pic])
        check(store.history.count == 3, "no duplicate pictures")
        let images = (try? FileManager.default.contentsOfDirectory(atPath: store.imagesDir.path)) ?? []
        check(images.count == 1, "one picture file")
        pb.clearContents()
        pb.writeObjects([URL(fileURLWithPath: "/etc/hosts") as NSURL, URL(fileURLWithPath: "/usr/bin") as NSURL])
        clip.poll()
        check(store.history.last?.paths.count == 2 && store.history.last?.kind == .files, "records files")
        clip.paused = true
        put([.string: Data("paused".utf8)])
        clip.paused = false
        clip.poll()
        check(store.history.count == 4, "records nothing on pause")

        // ---------- copying back ----------
        let files = store.history.last!
        check(clip.copy(files), "copies files back")
        let back = pb.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
        check(back.map(\.path) == ["/etc/hosts", "/usr/bin"], "files paste as files")
        clip.poll()
        check(store.history.count == 4 && store.history.last?.used == true, "own copy is not recorded again")
        let bold = store.history.first { !$0.html.isEmpty }!
        clip.copy(bold, plain: true)
        check(pb.string(forType: .html) == nil && pb.string(forType: .string) == "жирний", "plain copy drops formatting")
        clip.copy(store.history.first { $0.kind == .image }!)
        check(pb.data(forType: .png) == pic && pb.data(forType: .tiff) != nil, "picture pastes back")
        clip.copyTogether(store.history)
        check(pb.string(forType: .html)?.contains("data:image/png;base64") == true && pb.string(forType: .string)?.contains("Привіт\n\n") == true, "copies several together")

        // text together with a picture file from Finder: the picture itself, not its path
        let shotFile = dir.appendingPathComponent("Знімок екрана.png"), note = dir.appendingPathComponent("note.txt")
        try? pic.write(to: shotFile)
        try? Data("n".utf8).write(to: note)
        let word = Clip(kind: .text, text: "Лінки працюють"), pictureFile = Clip(kind: .files, text: shotFile.path)
        let flat = NSPasteboard.PasteboardType("com.apple.flat-rtfd")
        clip.copyTogether([word, pictureFile])
        check(pb.string(forType: .string) == "Лінки працюють", "text + picture file: no path in the text")
        check(pb.string(forType: .html)?.contains("data:image/png;base64," + pic.base64EncodedString()) == true, "text + picture file: picture in HTML")
        let rtfd = pb.data(forType: flat).flatMap { NSAttributedString(rtfd: $0, documentAttributes: nil) }
        check(rtfd?.containsAttachments(in: NSRange(location: 0, length: rtfd!.length)) == true && rtfd!.string.contains("Лінки працюють"), "text + picture file: picture for Notes and Mail")
        check(pb.data(forType: .png) == pic, "text + picture file: bare picture")
        // TextEdit and others give RTF without HTML
        let heavy = NSAttributedString(string: "жирний", attributes: [.font: NSFont.boldSystemFont(ofSize: 14)])
        clip.copyTogether([Clip(kind: .text, text: heavy.string, rtf: heavy.rtf(from: NSRange(location: 0, length: heavy.length))), pictureFile])
        let mixed = pb.data(forType: flat).flatMap { NSAttributedString(rtfd: $0, documentAttributes: nil) }
        let at = ((mixed?.string ?? "") as NSString).range(of: "жирний").location
        check(at != NSNotFound && (mixed?.attribute(.font, at: at, effectiveRange: nil) as? NSFont)?.fontDescriptor.symbolicTraits.contains(.bold) == true
              && pb.string(forType: .html)?.contains("жирний") == true, "RTF text + picture file: formatting stays")
        clip.copyTogether([word, Clip(kind: .files, text: note.path)])
        check(pb.string(forType: .string) == "Лінки працюють\n\n\(note.path)" && pb.data(forType: .png) == nil, "text + another file: path as before")
        clip.copyTogether([word, pictureFile], plain: true)
        check(pb.types?.contains(.html) == false && pb.string(forType: .string)?.hasSuffix(shotFile.path) == true, "plain text keeps the path")
        clip.copyTogether([pictureFile, Clip(kind: .files, text: note.path)])
        check((pb.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL])?.count == 2, "only files: paste as files")

        // ---------- disk ----------
        store.flush()
        let again = Store(dir: dir)
        check(again.history.map(\.id) == store.history.map(\.id) && again.history.map(\.html) == store.history.map(\.html), "history survives a restart")
        let perm = (try? FileManager.default.attributesOfItem(atPath: dir.appendingPathComponent("history.plist").path)[.posixPermissions]) as? Int
        check(perm == 0o600, "history is private to the user")
        store.clear()
        check(((try? FileManager.default.contentsOfDirectory(atPath: store.imagesDir.path)) ?? ["?"]).isEmpty, "clearing deletes pictures")
        for i in 0..<(Store.maxItems + 5) { store.add(Clip(kind: .text, text: "n\(i)")) }
        check(store.history.count == Store.maxItems && store.history.first?.text == "n5", "keeps the last \(Store.maxItems)")
        store.clear()

        // ---------- pinned entries ----------
        store.add(Clip(kind: .text, text: "address"))
        store.add(Clip(kind: .image, width: 640, height: 400, hash: "pin"), imageData: pic)
        store.setPinned(store.history.map(\.id), true)
        for i in 0..<(Store.maxItems + 5) { store.add(Clip(kind: .text, text: "n\(i)")) }
        check(store.history.count == Store.maxItems + 2 && store.history.first?.text == "address" && store.history[2].text == "n5", "the limit leaves pinned entries alone")
        store.add(Clip(kind: .text, text: "address"))
        store.markUsed([store.history.first { $0.kind == .image }!.id])
        store.clear()
        check(store.history.map(\.text) == ["address", ""] && store.history.allSatisfy { $0.pinnedAt != nil }, "copying keeps the pin, clearing keeps pinned entries")
        check(FileManager.default.fileExists(atPath: store.imageURL(store.history[1]).path), "a pinned picture keeps its file")
        store.flush()
        check(Store(dir: dir).history.map(\.pinnedAt) == store.history.map(\.pinnedAt), "pins survive a restart")
        let order = Row.build(store.history + [Clip(kind: .text, text: "new")], tab: .all, query: "", newestFirst: true)
        check(order.compactMap(\.clip?.text) == ["address", "", "new"], "pinned entries come first, in the order of pinning")
        store.setPinned(store.history.map(\.id), false)
        store.clear()
        check(store.history.isEmpty, "unpinned entries are cleared")

        check(ClipCell.shortDay(Date()) == "" && ClipCell.shortDay(Date(timeIntervalSinceNow: -86400)) == "вчора"
              && ClipCell.shortDay(Date(timeIntervalSince1970: 1_600_000_000)).hasSuffix(".09.2020"), "older pinned entries show their day")

        // ---------- window titles ----------
        check(!WindowTitles.enabled && WindowTitles.current(of: getpid()) == nil, "window titles are off by default")
        let titled = Clip(kind: .text, text: "x", app: "Notes", title: "Shopping list")
        check(titled.source == "Notes · Shopping list" && titled.matches("shopping"), "window title is shown and searchable")
        check(Clip(kind: .text, app: "Safari", title: "News - Safari").source == "News - Safari", "app name is not repeated")
        // history written before titles existed
        let oldDir = dir.appendingPathComponent("old")
        try? FileManager.default.createDirectory(at: oldDir, withIntermediateDirectories: true)
        let enc = PropertyListEncoder()
        var plist = (try? PropertyListSerialization.propertyList(from: enc.encode([titled]), format: nil)) as? [[String: Any]] ?? []
        plist[0]["title"] = nil
        try? PropertyListSerialization.data(fromPropertyList: plist, format: .binary, options: 0).write(to: oldDir.appendingPathComponent("history.plist"))
        check(Store(dir: oldDir).history.map(\.text) == ["x"], "older history still loads")

        // ---------- text ----------
        let m = KeyboardMaps.builtIn
        func tool(_ t: TextTool, _ s: String) -> String { TextTools.apply(t, to: NSAttributedString(string: s), maps: m).string }
        check(tool(.layout, "Ghbdsn? zr cghfdb&") == "Привіт, як справи?", "layout fix to Cyrillic")
        check(tool(.layout, "Руддщ") == "Hello", "layout fix to Latin")
        check(tool(.upper, "ґанок") == "ҐАНОК" && tool(.lower, "ЇЖАК") == "їжак", "upper and lower case")
        check(tool(.sentence, "ПРИВІТ. ЯК СПРАВИ?\nДОБРЕ, v1.5.x") == "Привіт. Як справи?\nДобре, v1.5.x", "sentence case")
        let inst = KeyboardMaps.installed()
        check(inst.toCyrillic["q"] == "й", "layout table from macOS")
        check(KeyboardMaps.label(UInt16(kVK_ANSI_V)) == "V", "key names")
        let dirty = #"<p onclick="x()">a</p><script>alert(1)</script><img src="http://x/y.png"><b style="background:url(http://x)">b</b><style>@import "http://x";</style><link href="http://x"><a href="http://ok">c</a>"#
        let clean = RichText.sanitize(dirty)
        check(!clean.contains("http://x") && !clean.contains("alert") && !clean.contains("onclick") && clean.contains("http://ok") && clean.contains("<b"), "editor page loads nothing: \(clean)")
        let rich = RichText.attributed(Clip(kind: .text, text: "x", html: "<p>Привіт <b>світ</b></p>"))
        check(rich.string.contains("Привіт світ"), "formatted text opens in the editor")
        let links = ["https://a.b/c", "www.site.ua", "/Users/me/a.txt", "~/Documents"], texts = ["hello", "a / b", "see https://a.b now", "и/или"]
        check(links.allSatisfy { Clip(kind: .text, text: $0).isLink } && !texts.contains { Clip(kind: .text, text: $0).isLink }, "links tab")

        // ---------- readable colours ----------
        // the worst wallpaper: white behind the dark window, black behind the light one
        for (name, behind) in [(NSAppearance.Name.darkAqua, 1.0), (.aqua, 0.0)] {
            NSAppearance(named: name)!.performAsCurrentDrawingAppearance {
                func over(_ c: NSColor, _ alpha: CGFloat?, _ b: [CGFloat]) -> [CGFloat] {
                    let c = c.usingColorSpace(.sRGB)!, a = alpha ?? c.alphaComponent
                    return zip([c.redComponent, c.greenComponent, c.blueComponent], b).map { $0 * a + $1 * (1 - a) }
                }
                func lum(_ c: [CGFloat]) -> CGFloat {
                    zip(c.map { $0 <= 0.04045 ? $0 / 12.92 : pow(($0 + 0.055) / 1.055, 2.4) }, [0.2126, 0.7152, 0.0722]).reduce(0) { $0 + $1.0 * $1.1 }
                }
                let b = CGFloat(behind)
                let back = over(.windowBackgroundColor, Look.tint, [b, b, b])
                // plain row, then a selected row with every accent colour macOS offers
                let accents: [(String, NSColor?)] = [("plain row", nil), ("blue", .systemBlue), ("purple", .systemPurple), ("pink", .systemPink), ("red", .systemRed),
                                                     ("orange", .systemOrange), ("yellow", .systemYellow), ("green", .systemGreen), ("graphite", .systemGray)]
                for (accent, color) in accents {
                    let row = color.map { over($0, Look.selection, back) } ?? back
                    for (what, c) in [("small", Look.secondary), ("main", NSColor.labelColor)] {
                        let l = [lum(over(c, nil, row)), lum(row)].sorted()
                        let ratio = (l[1] + 0.05) / (l[0] + 0.05)
                        check(ratio >= 4.5, "\(what) text contrast \(String(format: "%.1f", ratio)):1 (\(name.rawValue), \(accent))")
                    }
                }
            }
        }

        // ---------- hotkey ----------
        check(HotKey.standard.text == "⌃⇧Space" && HotKey(HotKey.standard.serialized) == .standard, "hotkey text")
        check(HotKeyCenter.shared.register(.standard), "hotkey registers without permissions")
        HotKeyCenter.shared.unregister()

        // ---------- window ----------
        @MainActor func fill() {
            store.remove(Set(store.history.map(\.id)))
            let now = Date()
            func add(_ min: Double, _ c: Clip, _ d: Data? = nil) { var c = c; c.time = now.addingTimeInterval(-min * 60); store.add(c, imageData: d) }
            add(60 * 74, Clip(kind: .text, text: "Замовлення №2041: доставка у четвер", app: "Mail"))
            add(60 * 26, Clip(kind: .text, text: "https://github.com/DenShysh/CopyTrail", app: "Safari"))
            add(60 * 25, Clip(kind: .files, text: "/Users/me/Documents/Звіт.pdf\n/Users/me/Documents/Фото.zip", app: "Finder"))
            add(95, Clip(kind: .text, text: "Легкий менеджер буфера обміну без інтернету й телеметрії", app: "Google Chrome", url: "https://bazhanka.app/about", html: "<b>x</b>"))
            add(42, Clip(kind: .image, app: "Preview", width: 640, height: 400, hash: "1"), pic)
            add(12, Clip(kind: .text, text: "let store = Store(dir: Store.defaultDir)", app: "Xcode", used: true))
            add(0, Clip(kind: .text, text: "Привіт! Надсилаю адресу: вул. Хрещатик, 1, Київ", app: "Telegram"))
        }
        UserDefaults.standard.set(false, forKey: "NewestFirst")

        // "selftest <folder> -AppleAccentColor 5": only pictures of the list with that accent colour, for this process alone
        if let accent = UserDefaults.standard.volatileDomain(forName: UserDefaults.argumentDomain)["AppleAccentColor"] {
            fill()
            let c = NSColor.controlAccentColor.usingColorSpace(.sRGB)!
            print("accent \(accent): " + String(format: "#%02X%02X%02X", Int(c.redComponent * 255), Int(c.greenComponent * 255), Int(c.blueComponent * 255)))
            for (theme, name) in [("light", NSAppearance.Name.aqua), ("dark", .darkAqua)] {
                app.appearance = NSAppearance(named: name)
                let p = Popup(store: store, clipboard: clip, actions: Actions())
                let f = NSScreen.main!.visibleFrame
                p.show(at: NSPoint(x: f.midX, y: f.midY))
                _ = p.handleKey(key(kVK_UpArrow, .shift))
                shot(p, out.appendingPathComponent("accent\(accent)-\(theme).png"))
                p.hide()
            }
            exit(failed == 0 ? 0 : 1)
        }
        let actions = Actions()
        fill()
        for (lang, dark) in [("uk", false), ("en", true)] {
            L.load(lang)
            app.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
            let p = Popup(store: store, clipboard: clip, actions: actions)
            p.hotkeyText = HotKey.standard.text
            let f = NSScreen.main!.visibleFrame
            p.show(at: NSPoint(x: f.midX, y: f.midY))
            pump()
            check(p.isVisible, "window opens (\(lang))")
            check(p.rows.filter { $0.clip == nil }.count == 3, "day titles")
            // buttons under the hidden title bar must still get the clicks
            let root = p.contentView!.superview!
            func buttons(_ v: NSView) -> [NSView] { v is NSSegmentedControl || (v is NSButton && v.superview is NSStackView) ? [v] : v.subviews.flatMap(buttons) }
            let hit = buttons(p.contentView!)
            check(hit.count == 3 && hit.allSatisfy { b in root.hitTest(root.convert(NSPoint(x: b.bounds.midX, y: b.bounds.midY), from: b))?.isDescendant(of: b) == true }, "header buttons are clickable")
            shot(p, out.appendingPathComponent("popup-\(lang).png"))

            if lang == "uk" {
                _ = p.handleKey(key(kVK_ANSI_2, .command, "2"))
                check(p.rows.compactMap(\.clip).allSatisfy { $0.kind == .image } && p.rows.count == 2, "pictures tab")
                shot(p, out.appendingPathComponent("popup-images.png"))
                _ = p.handleKey(key(kVK_ANSI_1, .command, "1"))
                _ = p.handleKey(key(kVK_UpArrow))
                _ = p.handleKey(key(kVK_F2))
                check(actions.edited?.app == "Xcode" && !p.isVisible, "F2 opens the editor for the selected row")
                p.show(at: NSPoint(x: f.midX, y: f.midY))
                _ = p.handleKey(key(kVK_UpArrow, .shift))
                _ = p.handleKey(key(kVK_UpArrow, .shift))
                shot(p, out.appendingPathComponent("popup-multi.png"))
                _ = p.handleKey(key(kVK_Delete, .command))
                check(store.history.count == 4, "deletes the selected group")
                fill()
                p.refresh()
                _ = p.handleKey(key(kVK_Return))
                check(!p.isVisible && pb.string(forType: .string)?.hasPrefix("Привіт!") == true, "Return copies and closes")
            }
            p.hide()
        }

        // pinned part of the window
        for (theme, name) in [("light", NSAppearance.Name.aqua), ("dark", .darkAqua)] {
            app.appearance = NSAppearance(named: name)
            fill()
            for i in 0..<20 { store.add(Clip(kind: .text, text: "Рядок \(i)", app: "Notes")) }
            let p = Popup(store: store, clipboard: clip, actions: actions)
            let f = NSScreen.main!.visibleFrame
            p.show(at: NSPoint(x: f.midX, y: f.midY))
            func tables(_ v: NSView) -> [ListTable] { (v as? ListTable).map { [$0] } ?? v.subviews.flatMap(tables) }
            let lists = tables(p.contentView!)   // pinned, the rest
            _ = p.handleKey(key(kVK_ANSI_P, .command, "p"))
            check(p.rows[1].clip?.text == "Рядок 19" && lists[0].numberOfRows == 2 && lists[0].selectedRow == 1, "⌘P pins the selected entry and keeps it selected")
            let picture = store.history.first { $0.kind == .image }!, link = store.history.first { $0.isLink }!
            store.setPinned([picture.id, link.id], true)
            p.refresh()
            pump()
            let shown = lists[0].enclosingScrollView!.frame.height
            check(shown == 28 + 3 * 54, "pinned entries are all in view (\(shown))")
            check(lists[1].visibleRect.maxY >= lists[1].bounds.maxY - 1, "the rest is scrolled to the newest entry")
            _ = p.handleKey(key(kVK_Home))
            check(lists[0].selectedRow == 1 && lists[1].selectedRow == -1, "Home goes to the first pinned entry")
            for _ in 0..<3 { _ = p.handleKey(key(kVK_DownArrow, .shift)) }
            check(lists[0].selectedRowIndexes.count == 3 && lists[1].selectedRowIndexes == [1], "⇧↓ selects from the pinned part into the rest")
            shot(p, out.appendingPathComponent("popup-pinned-\(theme).png"))
            _ = p.handleKey(key(kVK_Home))
            _ = p.handleKey(key(kVK_ANSI_P, .command, "p"))
            check(store.history.filter { $0.pinnedAt != nil }.count == 2 && store.history.last?.text == "Рядок 19", "⌘P unpins, the entry goes back to its place")
            store.setPinned(store.history.suffix(12).map(\.id), true)
            p.refresh()
            pump()
            check(lists[1].enclosingScrollView!.frame.height > lists[0].enclosingScrollView!.frame.height, "many pinned entries leave room for the rest")
            p.hide()
        }
        fill()

        L.load("uk")
        app.appearance = NSAppearance(named: .aqua)
        var edited: NSAttributedString?
        let ed = Editor(Clip(kind: .text, text: "x", html: "<h2>Ghbdsn</h2><p>zr <b>cghfdb</b>&amp; <a href='https://a.b'>link</a></p><ul><li>one</li><li>two</li></ul>"), onCopy: { t, _ in edited = t }, onClose: { _ in })
        ed.makeKeyAndOrderFront(nil)
        shot(ed, out.appendingPathComponent("editor.png"))
        ed.transform(.upper)
        _ = ed.performKeyEquivalent(with: key(kVK_ANSI_C, .command, "c"))
        check(edited?.string.contains("GHBDSN") == true && !ed.isVisible, "editor changes case, copies and closes")
        let hk = HotKeyWindow(current: .standard, apply: { _ in true }, closed: {})
        hk.makeKeyAndOrderFront(nil)
        shot(hk, out.appendingPathComponent("hotkey.png"))
        hk.close()
        store.clear()
        let p = Popup(store: store, clipboard: clip, actions: actions)
        p.hotkeyText = HotKey.standard.text
        p.show(at: .zero)
        shot(p, out.appendingPathComponent("popup-empty.png"))
        p.hide()
        store.flush()

        print(failed == 0 ? "ALL PASSED" : "\(failed) FAILED")
        exit(failed == 0 ? 0 : 1)
    }
}
