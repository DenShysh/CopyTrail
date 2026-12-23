import AppKit
import ServiceManagement

#if !SELFTEST
@main
enum Main {
    @MainActor static func main() {
        let delegate = AppDelegate()
        NSApplication.shared.delegate = delegate
        withExtendedLifetime(delegate) { NSApplication.shared.run() }
    }
}
#endif

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, PopupDelegate {
    private static let aboutURL = URL(string: "https://bazhanka.app/about/copytrail")!

    private let defaults = UserDefaults.standard
    private lazy var store = Store(dir: Store.defaultDir)
    private lazy var clipboard = Clipboard(store: store)
    private let hold = MiddleHold()
    private var popup: Popup!
    private var status: NSStatusItem!
    private var editors: [Editor] = []
    private var hotkeyWindow: HotKeyWindow?
    private var hotkey = HotKey.standard

    func applicationDidFinishLaunching(_ n: Notification) {
        L.load(defaults.string(forKey: "Language") ?? "auto")
        NSApp.mainMenu = Self.editMenu()

        status = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        status.button?.target = self
        status.button?.action = #selector(statusClicked)
        status.button?.sendAction(on: [.leftMouseDown, .rightMouseUp])

        hotkey = defaults.string(forKey: "Hotkey").flatMap(HotKey.init) ?? .standard
        HotKeyCenter.shared.onPress = { [weak self] in self?.togglePopup() }
        _ = HotKeyCenter.shared.register(hotkey)
        hold.onHold = { [weak self] in self?.showPopup() }
        hold.start()

        popup = Popup(store: store, clipboard: clipboard, actions: self)
        clipboard.onChange = { [weak self] in self?.popup.refresh() }
        clipboard.start()
        updateTexts()

        // a fresh install has only a menu bar icon: show the window once, it explains how to open it
        if !defaults.bool(forKey: "Welcomed") {
            defaults.set(true, forKey: "Welcomed")
            if let f = NSScreen.main?.visibleFrame { popup.show(at: NSPoint(x: f.midX, y: f.midY)) }
        }
    }

    /// Opening the app again while it runs shows the list.
    func applicationShouldHandleReopen(_ a: NSApplication, hasVisibleWindows: Bool) -> Bool {
        showPopup()
        return false
    }

    func applicationWillTerminate(_ n: Notification) {
        popup.hide()
        store.flush()
    }

    /// Never visible (no Dock icon), but gives text fields their ⌘X ⌘V ⌘A ⌘Z.
    static func editMenu() -> NSMenu {
        let edit = NSMenu(title: "Edit")
        edit.addItem(withTitle: "Undo", action: Selector(("undo:")), keyEquivalent: "z")
        edit.addItem(withTitle: "Redo", action: Selector(("redo:")), keyEquivalent: "Z")
        edit.addItem(withTitle: "Cut", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        edit.addItem(withTitle: "Copy", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        edit.addItem(withTitle: "Select All", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        let main = NSMenu()
        main.addItem(NSMenuItem())   // the application menu's place
        let item = NSMenuItem()
        item.submenu = edit
        main.addItem(item)
        return main
    }

    // ---------- list ----------
    private func showPopup() { popup.show(at: NSEvent.mouseLocation) }
    private func togglePopup() { if popup.isVisible { popup.hide() } else { showPopup() } }

    @objc private func statusClicked() {
        let e = NSApp.currentEvent
        if e?.type == .rightMouseUp || e?.modifierFlags.contains(.control) == true {
            popup.hide()
            status.menu = popupMenu()
            status.button?.performClick(nil)
            status.menu = nil
        } else if Date().timeIntervalSince(popup.hiddenAt) > 0.3 {
            togglePopup()
        }
    }

    func popupEdit(_ c: Clip) {
        let ed = Editor(c, onCopy: { [weak self] text, formatted in
            guard let self else { return }
            var new = Clip(kind: .text, text: text.string, app: c.app, url: c.url, used: true, title: c.title)
            if formatted {
                let all = NSRange(location: 0, length: text.length)
                new.rtf = text.rtf(from: all)
                if let d = try? text.data(from: all, documentAttributes: [.documentType: NSAttributedString.DocumentType.html, .characterEncoding: String.Encoding.utf8.rawValue]) {
                    new.html = String(decoding: d, as: UTF8.self)
                }
            }
            self.clipboard.writeText(new.text, html: new.html, rtf: new.rtf)
            self.store.add(new)
        }, onClose: { [weak self] e in
            DispatchQueue.main.async { self?.editors.removeAll { $0 === e } }
        })
        editors.append(ed)
        ed.makeKeyAndOrderFront(nil)
    }

    // ---------- menu ----------
    private func updateTexts() {
        popup.hotkeyText = hotkey.text
        let img = NSImage(systemSymbolName: clipboard.paused ? "pause.circle" : "list.clipboard", accessibilityDescription: "CopyTrail")
        img?.isTemplate = true
        status.button?.image = img
        status.button?.toolTip = clipboard.paused ? L.t("CopyTrail: пауза", "CopyTrail: paused")
            : L.t("CopyTrail: \(hotkey.text) або затисніть колесо миші. Меню: права кнопка.", "CopyTrail: \(hotkey.text) or hold the mouse wheel. Menu: right click.")
    }

    func popupMenu() -> NSMenu {
        let m = NSMenu()
        if #available(macOS 15.4, *), [.ask, .alwaysDeny].contains(NSPasteboard.general.accessBehavior) {
            m.add(L.t("Дозволити доступ до буфера…", "Allow clipboard access…"), "exclamationmark.triangle") { [weak self] in self?.popup.hide(); Self.explainAccess() }
            m.addItem(.separator())
        }
        m.add(L.t("Історія", "History") + " (\(hotkey.text))", "list.clipboard") { [weak self] in self?.showPopup() }
        m.add(L.t("Пауза запису", "Pause recording"), "pause", checked: clipboard.paused) { [weak self] in
            guard let self else { return }
            self.clipboard.paused.toggle()
            self.updateTexts()
            self.popup.refresh()
        }
        m.addItem(.separator())
        m.add(L.t("Гаряча клавіша…", "Hotkey…"), "keyboard") { [weak self] in self?.editHotkey() }
        let langs = NSMenu()
        for (code, name) in [("uk", "Українська"), ("en", "English")] {
            langs.add(name, checked: (code == "en") == L.en) { [weak self] in self?.setLanguage(code) }
        }
        let lang = NSMenuItem(title: "Мова / Language", action: nil, keyEquivalent: "")
        lang.image = NSImage(systemSymbolName: "globe", accessibilityDescription: nil)
        lang.submenu = langs
        m.addItem(lang)
        m.add(L.t("Запускати під час входу", "Open at login"), "power", checked: SMAppService.mainApp.status == .enabled) { [weak self] in self?.toggleAutostart() }
        let titles = m.add(L.t("Записувати заголовки вікон", "Record window titles"), "macwindow") { [weak self] in self?.toggleTitles() }
        titles.state = !WindowTitles.enabled ? .off : WindowTitles.allowed ? .on : .mixed
        m.addItem(.separator())
        m.add(L.t("Відкрити теку з даними", "Open data folder"), "folder") { [weak self] in
            guard let self else { return }
            self.popup.hide()
            NSWorkspace.shared.open(self.store.dir)
        }
        m.add(L.t("Очистити історію…", "Clear history…"), "trash") { [weak self] in self?.clearHistory() }
        m.addItem(.separator())
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""
        m.add(L.t("Про програму", "About") + " (\(version))", "info.circle") { [weak self] in self?.popup.hide(); NSWorkspace.shared.open(Self.aboutURL) }
        m.add(L.t("Вийти", "Quit"), "xmark") { NSApp.terminate(nil) }
        return m
    }

    @discardableResult
    private static func alert(_ title: String, _ text: String = "", buttons: [String] = ["OK"]) -> Bool {
        let a = NSAlert()
        a.messageText = title
        a.informativeText = text
        buttons.forEach { a.addButton(withTitle: $0) }
        NSApp.activate(ignoringOtherApps: true)
        return a.runModal() == .alertFirstButtonReturn
    }

    private static func explainAccess() {
        if alert(L.t("macOS обмежує доступ до буфера", "macOS restricts clipboard access"),
                 L.t("Щоб історія записувалась без запитань, відкрийте «Приватність і безпека», розділ про вставлення з інших програм, і дозвольте його для CopyTrail.",
                     "To record history without being asked each time, open Privacy & Security, find the section about pasting from other apps and allow it for CopyTrail."),
                 buttons: [L.t("Відкрити Параметри", "Open Settings"), L.t("Скасувати", "Cancel")]),
           let u = URL(string: "x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension?Privacy_Pasteboard") {
            NSWorkspace.shared.open(u)
        }
    }

    private func clearHistory() {
        popup.hide()
        let pins = store.history.contains { $0.pinnedAt != nil }
        if Self.alert(L.t("Видалити всю історію?", "Delete the whole history?"), pins ? L.t("Закріплені записи залишаться.", "Pinned entries will stay.") : "", buttons: [L.t("Видалити", "Delete"), L.t("Скасувати", "Cancel")]) { store.clear() }
    }

    private func setLanguage(_ code: String) {
        defaults.set(code, forKey: "Language")
        L.load(code)
        popup.hide()
        popup = Popup(store: store, clipboard: clipboard, actions: self)
        updateTexts()
    }

    private func toggleTitles() {
        if !WindowTitles.enabled {
            WindowTitles.enabled = true
            if !WindowTitles.allowed { popup.hide(); WindowTitles.askPermission() }
        } else if WindowTitles.allowed {
            WindowTitles.enabled = false
        } else {
            // on, but macOS doesn't allow it (yet, or after an update of the app)
            popup.hide()
            if Self.alert(L.t("macOS не дозволяє читати заголовки вікон", "macOS doesn't allow reading window titles"),
                          L.t("Увімкніть CopyTrail у «Приватність і безпека» → «Універсальний доступ». Якщо він там уже ввімкнений, видаліть його зі списку й додайте знову: після оновлення програми macOS забуває дозвіл.",
                              "Turn on CopyTrail in Privacy & Security → Accessibility. If it is already on there, remove it from the list and add it again: macOS forgets the permission after the app is updated."),
                          buttons: [L.t("Відкрити Параметри", "Open Settings"), L.t("Вимкнути опцію", "Turn the option off")]) {
                NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility")!)
            } else { WindowTitles.enabled = false }
        }
    }

    private func toggleAutostart() {
        let s = SMAppService.mainApp
        do {
            if s.status == .enabled { try s.unregister() } else { try s.register() }
        } catch {
            popup.hide()
            Self.alert(L.t("Не вдалося змінити автозапуск", "Could not change the login item"),
                       L.t("Перемістіть CopyTrail у теку «Програми» і спробуйте ще раз.", "Move CopyTrail to the Applications folder and try again.") + "\n\n" + error.localizedDescription)
        }
        if s.status == .requiresApproval { SMAppService.openSystemSettingsLoginItems() }
    }

    private func editHotkey() {
        popup.hide()
        if let w = hotkeyWindow { return w.makeKeyAndOrderFront(nil) }
        HotKeyCenter.shared.unregister()   // so pressing the current combination reaches the window
        let w = HotKeyWindow(current: hotkey, apply: { [weak self] k in
            guard let self, HotKeyCenter.shared.register(k) else { return false }
            self.hotkey = k
            self.defaults.set(k.serialized, forKey: "Hotkey")
            self.updateTexts()
            return true
        }, closed: { [weak self] in
            guard let self else { return }
            _ = HotKeyCenter.shared.register(self.hotkey)
            DispatchQueue.main.async { self.hotkeyWindow = nil }
        })
        hotkeyWindow = w
        NSApp.activate(ignoringOtherApps: true)
        w.makeKeyAndOrderFront(nil)
    }
}
