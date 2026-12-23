import AppKit
import Carbon.HIToolbox

/// A global shortcut: modifiers plus one ordinary key. Kept in the settings as "<carbon modifiers>,<key code>".
struct HotKey: Equatable {
    var mods: Int
    var code: UInt16

    static let standard = HotKey(mods: controlKey | shiftKey, code: UInt16(kVK_Space))

    init(mods: Int, code: UInt16) { self.mods = mods; self.code = code }

    init?(_ s: String) {
        let p = s.split(separator: ",").compactMap { Int($0) }
        guard p.count == 2, let c = UInt16(exactly: p[1]) else { return nil }
        self.init(mods: p[0], code: c)
        guard isValid else { return nil }
    }

    init(event e: NSEvent) { self.init(mods: Self.carbon(e.modifierFlags), code: e.keyCode) }

    static func carbon(_ f: NSEvent.ModifierFlags) -> Int {
        (f.contains(.command) ? cmdKey : 0) | (f.contains(.option) ? optionKey : 0) | (f.contains(.control) ? controlKey : 0) | (f.contains(.shift) ? shiftKey : 0)
    }

    private static let functionKeys: [Int: String] = [
        kVK_F1: "F1", kVK_F2: "F2", kVK_F3: "F3", kVK_F4: "F4", kVK_F5: "F5", kVK_F6: "F6", kVK_F7: "F7", kVK_F8: "F8", kVK_F9: "F9", kVK_F10: "F10",
        kVK_F11: "F11", kVK_F12: "F12", kVK_F13: "F13", kVK_F14: "F14", kVK_F15: "F15", kVK_F16: "F16", kVK_F17: "F17", kVK_F18: "F18", kVK_F19: "F19",
    ]
    private static let named: [Int: String] = [
        kVK_Space: "Space", kVK_Return: "↩", kVK_ANSI_KeypadEnter: "⌅", kVK_Tab: "⇥", kVK_Delete: "⌫", kVK_ForwardDelete: "⌦", kVK_Escape: "⎋",
        kVK_LeftArrow: "←", kVK_RightArrow: "→", kVK_UpArrow: "↑", kVK_DownArrow: "↓",
        kVK_Home: "↖", kVK_End: "↘", kVK_PageUp: "⇞", kVK_PageDown: "⇟",
    ]

    var isValid: Bool { mods & (cmdKey | optionKey | controlKey) != 0 || Self.functionKeys[Int(code)] != nil }
    var serialized: String { "\(mods),\(code)" }

    static func modsText(_ mods: Int) -> String {
        (mods & controlKey != 0 ? "⌃" : "") + (mods & optionKey != 0 ? "⌥" : "") + (mods & shiftKey != 0 ? "⇧" : "") + (mods & cmdKey != 0 ? "⌘" : "")
    }

    var text: String {
        Self.modsText(mods) + (Self.functionKeys[Int(code)] ?? Self.named[Int(code)] ?? KeyboardMaps.label(code))
    }
}

/// Registers the global hotkey with macOS. This API needs no Accessibility or Input Monitoring permission.
@MainActor
final class HotKeyCenter {
    static let shared = HotKeyCenter()
    var onPress: () -> Void = {}
    private var ref: EventHotKeyRef?
    private var handlerInstalled = false

    func register(_ k: HotKey) -> Bool {
        unregister()
        if !handlerInstalled {
            var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
            InstallEventHandler(GetApplicationEventTarget(), { _, _, _ in
                DispatchQueue.main.async { HotKeyCenter.shared.onPress() }
                return noErr
            }, 1, &spec, nil, nil)
            handlerInstalled = true
        }
        let id = EventHotKeyID(signature: 0x4350_5452 /* CPTR */, id: 1)
        return RegisterEventHotKey(UInt32(k.code), UInt32(k.mods), id, GetApplicationEventTarget(), 0, &ref) == noErr
    }

    func unregister() {
        if let ref { UnregisterEventHotKey(ref) }
        ref = nil
    }
}

/// Fires when the middle mouse button is held still for a second. Mouse events need no permission either.
@MainActor
final class MiddleHold: NSObject {
    var onHold: () -> Void = {}
    private var monitors: [Any] = []
    private var timer: Timer?
    private var downAt = NSPoint.zero

    func start() {
        let mask: NSEvent.EventTypeMask = [.otherMouseDown, .otherMouseUp, .otherMouseDragged]
        if let m = NSEvent.addGlobalMonitorForEvents(matching: mask, handler: { [weak self] e in self?.handle(e) }) { monitors.append(m) }
        if let m = NSEvent.addLocalMonitorForEvents(matching: mask, handler: { [weak self] e in self?.handle(e); return e }) { monitors.append(m) }
    }

    private func handle(_ e: NSEvent) {
        guard e.buttonNumber == 2 else { return }
        let p = NSEvent.mouseLocation
        switch e.type {
        case .otherMouseDown:
            downAt = p
            timer?.invalidate()
            timer = .scheduledTimer(timeInterval: 1, target: self, selector: #selector(fire), userInfo: nil, repeats: false)
        case .otherMouseDragged:
            if hypot(p.x - downAt.x, p.y - downAt.y) > 30 { timer?.invalidate() }
        default:
            timer?.invalidate()
        }
    }

    @objc private func fire() { onHold() }
}

/// "Hotkey" window: press a new combination, then Save.
@MainActor
final class HotKeyWindow: NSPanel, NSWindowDelegate {
    private var current: HotKey
    private let combo = NSTextField(labelWithString: "")
    private let note = NSTextField(wrappingLabelWithString: "")
    private let apply: (HotKey) -> Bool
    private let closed: () -> Void
    private let rule = L.t("Потрібна клавіша ⌘, ⌥ або ⌃ разом зі звичайною клавішею.", "Needs ⌘, ⌥ or ⌃ together with an ordinary key.")

    init(current: HotKey, apply: @escaping (HotKey) -> Bool, closed: @escaping () -> Void) {
        self.current = current
        self.apply = apply
        self.closed = closed
        super.init(contentRect: NSRect(x: 0, y: 0, width: 400, height: 200), styleMask: [.titled, .closable], backing: .buffered, defer: false)
        title = L.t("Гаряча клавіша", "Hotkey")
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
        level = .floating
        delegate = self

        let hint = NSTextField(wrappingLabelWithString: L.t("Натисніть нову комбінацію клавіш, наприклад ⌃⇧Space.", "Press a new key combination, for example ⌃⇧Space."))
        combo.font = .systemFont(ofSize: 28, weight: .semibold)
        combo.alignment = .center
        note.font = .systemFont(ofSize: 11)
        note.textColor = .secondaryLabelColor
        let def = NSButton(title: L.t("За замовчуванням", "Default"), target: self, action: #selector(useDefault))
        let cancel = NSButton(title: L.t("Скасувати", "Cancel"), target: self, action: #selector(cancelIt))
        let save = NSButton(title: L.t("Зберегти", "Save"), target: self, action: #selector(saveIt))
        save.bezelColor = .controlAccentColor
        let buttons = NSStackView(views: [def, NSView(), cancel, save])
        let stack = NSStackView(views: [hint, combo, note, buttons])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 14
        stack.edgeInsets = NSEdgeInsets(top: 18, left: 20, bottom: 18, right: 20)
        stack.translatesAutoresizingMaskIntoConstraints = false
        contentView = stack
        NSLayoutConstraint.activate([
            stack.widthAnchor.constraint(equalToConstant: 420),
            combo.widthAnchor.constraint(equalTo: stack.widthAnchor, constant: -40),
            buttons.widthAnchor.constraint(equalTo: stack.widthAnchor, constant: -40),
        ])
        show(current)
        setContentSize(stack.fittingSize)
        center()
    }

    private func show(_ k: HotKey) {
        combo.stringValue = k.text
        note.stringValue = rule
        note.textColor = .secondaryLabelColor
    }

    private func fail(_ s: String) {
        note.stringValue = s
        note.textColor = .systemRed
    }

    /// Every key goes to the recorder; Esc alone cancels and Return alone saves.
    override func sendEvent(_ e: NSEvent) {
        if e.type == .flagsChanged {
            let m = HotKey.carbon(e.modifierFlags)
            combo.stringValue = m == 0 ? current.text : HotKey.modsText(m) + "…"
            return
        }
        guard e.type == .keyDown else { return super.sendEvent(e) }
        let k = HotKey(event: e)
        if k.mods == 0, k.code == UInt16(kVK_Escape) { return close() }
        if k.mods == 0, k.code == UInt16(kVK_Return) { return saveIt() }
        guard k.isValid else { return fail(rule) }
        current = k
        show(k)
    }

    // command combinations arrive here, not in sendEvent's keyDown path of a normal window
    override func performKeyEquivalent(with e: NSEvent) -> Bool {
        sendEvent(e)
        return true
    }

    @objc private func useDefault() { current = .standard; show(current) }
    @objc private func cancelIt() { close() }
    @objc private func saveIt() {
        if apply(current) { close() } else {
            fail(L.t("\(current.text) вже зайнята іншою програмою. Оберіть іншу комбінацію.", "\(current.text) is already used by another app. Choose another combination."))
        }
    }

    func windowWillClose(_ notification: Notification) { closed() }
}
