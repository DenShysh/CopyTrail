import AppKit
import Carbon.HIToolbox

/// Editor for one text entry. ⌘C copies the selection (or everything) as a new entry; the original stays in the history.
@MainActor
final class Editor: NSPanel, NSWindowDelegate {
    private let text = NSTextView()
    private let formatted: Bool
    private let onCopy: (NSAttributedString, Bool) -> Void
    private let onClose: (Editor) -> Void

    init(_ clip: Clip, onCopy: @escaping (NSAttributedString, Bool) -> Void, onClose: @escaping (Editor) -> Void) {
        formatted = clip.hasFormatting
        self.onCopy = onCopy
        self.onClose = onClose
        super.init(contentRect: NSRect(x: 0, y: 0, width: 600, height: 480),
                   styleMask: [.titled, .closable, .resizable, .nonactivatingPanel], backing: .buffered, defer: false)
        title = L.t("Редагування", "Edit")
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
        level = .floating
        collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary]
        minSize = NSSize(width: 460, height: 240)
        delegate = self

        let scroll = NSScrollView()
        scroll.hasVerticalScroller = true
        scroll.documentView = text
        text.minSize = .zero
        text.maxSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: .greatestFiniteMagnitude)
        text.isVerticallyResizable = true
        text.autoresizingMask = [.width]
        text.textContainer?.widthTracksTextView = true
        text.textContainerInset = NSSize(width: 10, height: 12)
        text.allowsUndo = true
        text.isRichText = formatted
        text.importsGraphics = false
        text.isAutomaticQuoteSubstitutionEnabled = false
        text.isAutomaticDashSubstitutionEnabled = false
        text.isAutomaticTextReplacementEnabled = false
        text.isAutomaticSpellingCorrectionEnabled = false
        text.isAutomaticLinkDetectionEnabled = false
        // colours copied from a page are meant for white paper
        if formatted { scroll.appearance = NSAppearance(named: .aqua) }
        let content = RichText.attributed(clip)
        text.textStorage?.setAttributedString(formatted ? content : NSAttributedString(string: clip.text))
        if !formatted {
            text.font = .systemFont(ofSize: 14)
            text.textColor = .textColor
        }

        let tools = NSStackView(views: [
            tool(L.t("Розкладка", "Layout"), "keyboard", L.t("Виправити розкладку: Ghbdsn → Привіт  (⌘⇧X)", "Fix keyboard layout: Ghbdsn → Привіт  (⌘⇧X)"), #selector(layoutTool)),
            tool("АБВ", nil, L.t("ВЕЛИКІ ЛІТЕРИ  (⌘⇧U)", "UPPERCASE  (⌘⇧U)"), #selector(upperTool)),
            tool("абв", nil, L.t("малі літери  (⌘⇧L)", "lowercase  (⌘⇧L)"), #selector(lowerTool)),
            tool("Абв", nil, L.t("Як у реченні  (⌘⇧S)", "Sentence case  (⌘⇧S)"), #selector(sentenceTool)),
        ])
        let hint = NSTextField(labelWithString: L.t("⌘C копіює виділене або весь текст · Esc закриває", "⌘C copies the selection or all text · Esc closes"))
        hint.font = .systemFont(ofSize: 11)
        hint.textColor = .secondaryLabelColor
        hint.lineBreakMode = .byTruncatingTail
        hint.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        let copy = NSButton(title: L.t("Копіювати", "Copy"), target: self, action: #selector(copyIt))
        copy.bezelColor = .controlAccentColor
        let bottom = NSStackView(views: [hint, NSView(), copy])

        let root = NSView()
        contentView = root
        for v in [tools, scroll, bottom] {
            v.translatesAutoresizingMaskIntoConstraints = false
            root.addSubview(v)
        }
        NSLayoutConstraint.activate([
            tools.topAnchor.constraint(equalTo: root.topAnchor, constant: 10),
            tools.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 12),
            scroll.topAnchor.constraint(equalTo: tools.bottomAnchor, constant: 10),
            scroll.leadingAnchor.constraint(equalTo: root.leadingAnchor),
            scroll.trailingAnchor.constraint(equalTo: root.trailingAnchor),
            scroll.bottomAnchor.constraint(equalTo: bottom.topAnchor, constant: -10),
            bottom.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 14),
            bottom.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -12),
            bottom.bottomAnchor.constraint(equalTo: root.bottomAnchor, constant: -10),
        ])
        center()
        setFrameUsingName("Editor")
        makeFirstResponder(text)
    }

    override var canBecomeKey: Bool { true }

    private func tool(_ title: String, _ symbol: String?, _ tip: String, _ action: Selector) -> NSButton {
        let b = NSButton(title: title, target: self, action: action)
        if let symbol {
            b.image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)
            b.imagePosition = .imageLeading
        }
        b.toolTip = tip
        b.refusesFirstResponder = true
        return b
    }

    func transform(_ t: TextTool) {
        guard let storage = text.textStorage, storage.length > 0 else { return }
        let sel = text.selectedRange()
        let range = sel.length > 0 ? sel : NSRange(location: 0, length: storage.length)
        let before = (storage.string as NSString).substring(to: range.location)
        let new = TextTools.apply(t, to: storage.attributedSubstring(from: range), after: before)
        guard text.shouldChangeText(in: range, replacementString: new.string) else { return }
        storage.replaceCharacters(in: range, with: new)
        text.didChangeText()
        if sel.length > 0 { text.setSelectedRange(NSRange(location: range.location, length: new.length)) }
    }

    @objc private func layoutTool() { transform(.layout) }
    @objc private func upperTool() { transform(.upper) }
    @objc private func lowerTool() { transform(.lower) }
    @objc private func sentenceTool() { transform(.sentence) }

    @objc private func copyIt() {
        guard let storage = text.textStorage, storage.length > 0 else { return }
        let sel = text.selectedRange()
        onCopy(sel.length > 0 ? storage.attributedSubstring(from: sel) : NSAttributedString(attributedString: storage), formatted)
        close()
    }

    override func sendEvent(_ e: NSEvent) {
        if e.type == .keyDown, handleKey(e) { return }
        super.sendEvent(e)
    }

    override func performKeyEquivalent(with e: NSEvent) -> Bool {
        (e.type == .keyDown && handleKey(e)) || super.performKeyEquivalent(with: e)
    }

    private func handleKey(_ e: NSEvent) -> Bool {
        if text.hasMarkedText() { return false }
        let mods = e.modifierFlags.intersection([.command, .option, .control, .shift])
        if Int(e.keyCode) == kVK_Escape, mods.isEmpty { close(); return true }
        switch (e.characters(byApplyingModifiers: .command)?.lowercased(), mods) {
        case ("c", .command): copyIt()
        case ("x", [.command, .shift]): transform(.layout)
        case ("u", [.command, .shift]): transform(.upper)
        case ("l", [.command, .shift]): transform(.lower)
        case ("s", [.command, .shift]): transform(.sentence)
        default: return false
        }
        return true
    }

    func windowWillClose(_ n: Notification) {
        saveFrame(usingName: "Editor")
        onClose(self)
    }
}
