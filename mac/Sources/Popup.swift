import AppKit
import Carbon.HIToolbox

enum Tab: Int, CaseIterable {
    case all, images, text, links

    var name: String {
        switch self {
        case .all: return L.t("Всі", "All")
        case .images: return L.t("Зображення", "Images")
        case .text: return L.t("Текст", "Text")
        case .links: return L.t("Посилання і файли", "Links and files")
        }
    }

    var symbol: String { ["square.grid.2x2", "photo", "textformat", "link"][rawValue] }

    func contains(_ c: Clip) -> Bool {
        switch self {
        case .all: return true
        case .images: return c.kind == .image
        case .links: return c.isLink
        case .text: return c.kind == .text && !c.isLink
        }
    }
}

enum Row {
    case pins
    case day(Date)
    case clip(Clip)

    var clip: Clip? { if case .clip(let c) = self { return c } else { return nil } }

    /// The list as shown: filtered, in the chosen order, with a title before each day. Pinned entries come first.
    static func build(_ history: [Clip], tab: Tab, query: String, newestFirst: Bool) -> [Row] {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        var clips = history.filter { tab.contains($0) && (q.count < 2 || $0.matches(q)) }
        if newestFirst { clips.reverse() }
        let pinned = clips.filter { $0.pinnedAt != nil }.sorted { $0.pinnedAt! < $1.pinnedAt! }
        var rows: [Row] = pinned.isEmpty ? [] : [.pins] + pinned.map(Row.clip), day: Date?
        for c in clips where c.pinnedAt == nil {
            let d = Calendar.current.startOfDay(for: c.time)
            if d != day { rows.append(.day(d)); day = d }
            rows.append(.clip(c))
        }
        return rows
    }
}

@MainActor
protocol PopupDelegate: AnyObject {
    func popupEdit(_ c: Clip)
    func popupMenu() -> NSMenu
}

/// The history window. It never activates CopyTrail itself, so the app you were in stays active
/// and ⌘V works there right after the window closes.
@MainActor
final class Popup: NSPanel, NSWindowDelegate, NSTableViewDataSource, NSTableViewDelegate, NSSearchFieldDelegate, NSMenuDelegate {
    private let store: Store
    private let clipboard: Clipboard
    private weak var actions: PopupDelegate?
    /// Pinned rows, then the rest. Everywhere below a "row" is an index in this list; the two tables show its two parts.
    private(set) var rows: [Row] = []
    private var split = 0   // the first row that is not in the pinned part
    private var filter = Tab.all
    private var hoverRow = -1
    /// When it was last closed: a click on the menu bar icon closes it first and must not reopen it.
    private(set) var hiddenAt = Date.distantPast

    private let search = NSSearchField()
    private let table = ListTable()
    private let scroll = NSScrollView()
    /// Pinned entries have their own area at the top, so they stay in view wherever the rest is scrolled.
    private let pinTable = ListTable()
    private let pinScroll = NSScrollView()
    private let pinLine = LineView()
    private lazy var pinHeight = pinScroll.heightAnchor.constraint(equalToConstant: 0)
    private var anchorRow: Int?, cursorRow: Int?   // selection with ⇧↑ and ⇧↓
    private var pinClick = Date.distantPast
    private let count = NSTextField(labelWithString: "")
    private let tabs = NSSegmentedControl()
    private let sort = NSButton()
    private let gear = NSButton()
    private let empty = NSTextField(wrappingLabelWithString: "")
    private let preview = PreviewPanel()
    var hotkeyText = ""

    private var newestFirst: Bool {
        get { UserDefaults.standard.bool(forKey: "NewestFirst") }
        set { UserDefaults.standard.set(newValue, forKey: "NewestFirst") }
    }

    init(store: Store, clipboard: Clipboard, actions: PopupDelegate) {
        self.store = store
        self.clipboard = clipboard
        self.actions = actions
        super.init(contentRect: NSRect(x: 0, y: 0, width: 540, height: 640),
                   styleMask: [.titled, .fullSizeContentView, .resizable, .nonactivatingPanel], backing: .buffered, defer: false)
        title = "CopyTrail"
        titleVisibility = .hidden
        titlebarAppearsTransparent = true
        isMovableByWindowBackground = true
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
        level = .floating
        collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary]
        animationBehavior = .utilityWindow
        minSize = NSSize(width: 400, height: 320)
        for b in [NSWindow.ButtonType.closeButton, .miniaturizeButton, .zoomButton] { standardWindowButton(b)?.isHidden = true }
        delegate = self
        build()
        setFrameUsingName("Popup")
    }

    override var canBecomeKey: Bool { true }

    // ---------- layout ----------
    private func build() {
        let back = Backdrop()
        contentView = back

        let icon = NSImageView(image: NSApp.applicationIconImage)
        let name = NSTextField(labelWithString: "CopyTrail")
        name.font = .systemFont(ofSize: 14, weight: .semibold)
        name.setContentCompressionResistancePriority(.required, for: .horizontal)
        count.font = .systemFont(ofSize: 11)
        count.textColor = Look.secondary
        count.lineBreakMode = .byTruncatingTail
        count.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)

        tabs.segmentCount = Tab.allCases.count
        tabs.trackingMode = .selectOne
        for t in Tab.allCases {
            tabs.setImage(NSImage(systemSymbolName: t.symbol, accessibilityDescription: t.name), forSegment: t.rawValue)
            tabs.setWidth(34, forSegment: t.rawValue)
        }
        tabs.target = self
        tabs.action = #selector(tabClicked)

        for (b, action) in [(sort, #selector(toggleSort)), (gear, #selector(showMenu))] {
            b.isBordered = false
            b.imagePosition = .imageOnly
            b.contentTintColor = Look.secondary
            b.target = self
            b.action = action
        }
        gear.image = NSImage(systemSymbolName: "gearshape", accessibilityDescription: L.t("Меню", "Menu"))
        gear.toolTip = L.t("Меню й налаштування", "Menu and settings")

        let header = NSStackView(views: [icon, name, count, NSView(), tabs, sort, gear])
        header.spacing = 8
        header.setCustomSpacing(12, after: tabs)

        for (table, scroll) in [(pinTable, pinScroll), (table, scroll)] {
            table.addTableColumn(NSTableColumn(identifier: .init("clip")))
            table.headerView = nil
            table.style = .fullWidth
            table.backgroundColor = .clear
            table.intercellSpacing = .zero
            table.allowsMultipleSelection = true
            table.allowsEmptySelection = true
            table.dataSource = self
            table.delegate = self
            table.target = self
            table.doubleAction = #selector(doubleClicked)
            table.onHover = { [weak self, unowned table] in self?.hover(table, $0) }
            table.onPress = { [weak self, unowned table] in self?.pressed(table, $0) ?? false }
            let menu = NSMenu()
            menu.delegate = self
            menu.autoenablesItems = false
            table.menu = menu

            scroll.documentView = table
            scroll.drawsBackground = false
            scroll.hasVerticalScroller = true
            scroll.scrollerStyle = .overlay
            scroll.automaticallyAdjustsContentInsets = false
        }

        empty.alignment = .center
        empty.textColor = Look.secondary
        empty.isSelectable = false

        search.controlSize = .large
        search.font = .systemFont(ofSize: 14)
        search.placeholderAttributedString = NSAttributedString(string: L.t("Пошук від 2 символів", "Search (2+ characters)"),
                                                                attributes: [.foregroundColor: Look.secondary, .font: NSFont.systemFont(ofSize: 14)])
        search.delegate = self
        search.focusRingType = .none

        for v in [header, pinScroll, scroll, pinLine, empty, search] {
            v.translatesAutoresizingMaskIntoConstraints = false
            back.addSubview(v)
        }
        NSLayoutConstraint.activate([
            icon.widthAnchor.constraint(equalToConstant: 26),
            icon.heightAnchor.constraint(equalToConstant: 26),
            header.topAnchor.constraint(equalTo: back.topAnchor, constant: 10),
            header.leadingAnchor.constraint(equalTo: back.leadingAnchor, constant: 14),
            header.trailingAnchor.constraint(equalTo: back.trailingAnchor, constant: -14),
            header.heightAnchor.constraint(equalToConstant: 28),
            pinScroll.topAnchor.constraint(equalTo: header.bottomAnchor, constant: 8),
            pinScroll.leadingAnchor.constraint(equalTo: back.leadingAnchor),
            pinScroll.trailingAnchor.constraint(equalTo: back.trailingAnchor),
            pinHeight,
            pinLine.topAnchor.constraint(equalTo: pinScroll.bottomAnchor),
            pinLine.leadingAnchor.constraint(equalTo: back.leadingAnchor),
            pinLine.trailingAnchor.constraint(equalTo: back.trailingAnchor),
            pinLine.heightAnchor.constraint(equalToConstant: 1),
            scroll.topAnchor.constraint(equalTo: pinScroll.bottomAnchor),
            scroll.leadingAnchor.constraint(equalTo: back.leadingAnchor),
            scroll.trailingAnchor.constraint(equalTo: back.trailingAnchor),
            scroll.bottomAnchor.constraint(equalTo: search.topAnchor, constant: -8),
            empty.centerXAnchor.constraint(equalTo: scroll.centerXAnchor),
            empty.centerYAnchor.constraint(equalTo: scroll.centerYAnchor),
            empty.widthAnchor.constraint(equalTo: scroll.widthAnchor, constant: -80),
            search.leadingAnchor.constraint(equalTo: back.leadingAnchor, constant: 12),
            search.trailingAnchor.constraint(equalTo: back.trailingAnchor, constant: -12),
            search.bottomAnchor.constraint(equalTo: back.bottomAnchor, constant: -12),
        ])
    }

    // ---------- showing / hiding ----------
    func show(at p: NSPoint) {
        search.stringValue = ""
        filter = .all   // every opening starts on "All"
        if let area = (NSScreen.screens.first { NSMouseInRect(p, $0.frame, false) } ?? NSScreen.main)?.visibleFrame {
            var f = frame
            f.size.width = min(f.width, area.width)
            f.size.height = min(f.height, area.height)
            f.origin.x = max(area.minX, min(p.x - f.width / 2, area.maxX - f.width))
            f.origin.y = max(area.minY, min(p.y - f.height / 2, area.maxY - f.height))
            setFrame(f, display: true)
        }
        makeKeyAndOrderFront(nil)
        contentView?.layoutSubtreeIfNeeded()
        reload()
        makeFirstResponder(search)
        (search.currentEditor() as? NSTextView)?.insertionPointColor = .labelColor
    }

    func hide() {
        guard isVisible else { return }
        preview.hide()
        saveFrame(usingName: "Popup")
        orderOut(nil)
        hiddenAt = Date()
    }

    func windowDidResignKey(_ n: Notification) { hide() }

    func windowDidResize(_ n: Notification) { anchor() }

    // ---------- data ----------
    func refresh() { if isVisible { reload() } }

    /// Reads the history again. Selects the given entry, or the newest one.
    private func reload(select keep: UUID? = nil) {
        let q = search.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        rows = Row.build(store.history, tab: filter, query: q, newestFirst: newestFirst)
        split = rows.firstIndex { if case .day = $0 { return true } else { return false } } ?? rows.count
        hoverRow = -1
        anchorRow = nil
        cursorRow = nil
        for t in [pinTable, table] {
            t.reloadData()
            t.layoutSubtreeIfNeeded()
        }
        anchor()

        tabs.selectedSegment = filter.rawValue
        for t in Tab.allCases {
            tabs.setToolTip("\(t.name) · \(store.history.filter(t.contains).count)   (⌘\(t.rawValue + 1))", forSegment: t.rawValue)
        }
        sort.image = NSImage(systemSymbolName: newestFirst ? "arrow.up" : "arrow.down", accessibilityDescription: L.t("Порядок", "Order"))
        sort.toolTip = newestFirst ? L.t("нові вгорі", "newest on top") : L.t("нові внизу", "newest at bottom")

        empty.isHidden = !rows.isEmpty
        if store.history.isEmpty {
            empty.stringValue = L.t("Скопіюйте щось, і воно з'явиться тут.\n\nЩоб відкрити список, натисніть \(hotkeyText), затисніть колесо миші на 1 секунду або клацніть іконку в рядку меню.",
                                    "Copy something and it will appear here.\n\nTo open the list, press \(hotkeyText), hold the mouse wheel for 1 second or click the menu bar icon.")
        } else {
            empty.stringValue = q.count >= 2 ? L.t("Нічого не знайдено", "Nothing found") : L.t("Тут поки порожньо", "Nothing here yet")
        }

        if let keep, let row = rows.firstIndex(where: { $0.clip?.id == keep }) { return select(row) }
        // the newest entry; a pinned one only when there is nothing else
        let last = newestFirst ? rows.indices.first { $0 >= split && rows[$0].clip != nil } ?? rows.firstIndex { $0.clip != nil }
                               : rows.lastIndex { $0.clip != nil }
        if let last { select(last) } else { updateCount() }
        if newestFirst, split < rows.count { table.scrollRowToVisible(0) }
    }

    /// With "newest at bottom" a short list sits at the bottom, like in a chat.
    /// Pinned rows get the height they need, but leave more than half of the list to the rest.
    private func anchor() {
        contentView?.layoutSubtreeIfNeeded()
        let room = pinScroll.frame.height + scroll.frame.height
        let pins = split == 0 ? 0 : pinTable.rect(ofRow: split - 1).maxY
        let height = min(pins, split == rows.count ? room : (room * 0.45).rounded())
        if pinHeight.constant != height {
            pinHeight.constant = height
            contentView?.layoutSubtreeIfNeeded()
        }
        pinLine.isHidden = split == 0 || split == rows.count

        let content = table.numberOfRows == 0 ? 0 : table.rect(ofRow: table.numberOfRows - 1).maxY
        let gap = newestFirst ? 0 : max(0, scroll.bounds.height - content)
        if scroll.contentInsets.top != gap {
            scroll.contentInsets.top = gap
            scroll.contentView.scroll(to: NSPoint(x: 0, y: -gap))
            scroll.reflectScrolledClipView(scroll.contentView)
        }
    }

    /// The table that shows the row, and its number there.
    private func place(_ row: Int) -> (table: ListTable, row: Int) { row < split ? (pinTable, row) : (table, row - split) }
    private func offset(_ t: NSTableView) -> Int { t === pinTable ? 0 : split }

    private var selectedRows: IndexSet {
        pinTable.selectedRowIndexes.union(IndexSet(table.selectedRowIndexes.map { $0 + split }))
    }

    private func select(_ set: IndexSet, show row: Int) {
        pinTable.selectRowIndexes(IndexSet(set.filter { $0 < split }), byExtendingSelection: false)
        table.selectRowIndexes(IndexSet(set.filter { $0 >= split }.map { $0 - split }), byExtendingSelection: false)
        let p = place(row)
        p.table.scrollRowToVisible(p.row)
    }

    private func select(_ row: Int) { select([row], show: row) }

    private var selected: [Clip] { selectedRows.compactMap { rows.indices.contains($0) ? rows[$0].clip : nil } }

    /// Before a table handles a click. The two tables act as one list: a plain click in one clears the selection in the other,
    /// a ⇧click can reach from one into the other. True if there is nothing left to do.
    private func pressed(_ t: ListTable, _ e: NSEvent) -> Bool {
        anchorRow = nil
        cursorRow = nil
        if e.modifierFlags.contains(.command) { return false }
        let other = t === table ? pinTable : table
        let row = t.row(at: t.convert(e.locationInWindow, from: nil))
        if e.modifierFlags.contains(.shift), row >= 0, t.selectedRowIndexes.isEmpty,
           let from = t === table ? selectedRows.first : selectedRows.last {
            let to = row + offset(t)
            select(IndexSet((min(from, to)...max(from, to)).filter { rows[$0].clip != nil }), show: to)
            return true
        }
        other.deselectAll(nil)
        return false
    }

    private func updateCount() {
        let n = selected.count
        let shown = rows.filter { $0.clip != nil }.count
        var s = "\(shown)"
        if n > 1 {
            s = L.t("виділено \(n) · ⌘C копіює разом", "\(n) selected · ⌘C copies together")
        } else if search.stringValue.trimmingCharacters(in: .whitespacesAndNewlines).count >= 2 {
            s = L.t("знайдено \(shown) з ", "found \(shown) of ") + "\(store.history.filter(filter.contains).count)"
        }
        count.stringValue = (clipboard.paused ? L.t("пауза · ", "paused · ") : "") + s
    }

    // ---------- table ----------
    func numberOfRows(in t: NSTableView) -> Int { t === pinTable ? split : rows.count - split }

    func tableView(_ t: NSTableView, heightOfRow row: Int) -> CGFloat { rows[row + offset(t)].clip == nil ? 28 : 54 }

    func tableView(_ t: NSTableView, shouldSelectRow row: Int) -> Bool { rows[row + offset(t)].clip != nil }

    func tableView(_ t: NSTableView, rowViewForRow row: Int) -> NSTableRowView? { CardRow() }

    func tableView(_ t: NSTableView, viewFor col: NSTableColumn?, row: Int) -> NSView? {
        switch rows[row + offset(t)] {
        case .pins: return TitleCell(L.t("Закріплені", "Pinned"))
        case .day(let d): return TitleCell(TitleCell.day(d))
        case .clip(let c):
            let cell = ClipCell(c, image: c.kind == .image ? store.imageURL(c) : nil)
            cell.onEdit = { [weak self] in self?.edit(c) }
            cell.onPin = { [weak self] in
                self?.pinClick = Date()
                self?.togglePin([c])
            }
            return cell
        }
    }

    func tableViewSelectionDidChange(_ n: Notification) {
        updateCount()
        updatePreview()
    }

    private func hover(_ t: ListTable, _ row: Int) {
        if row >= 0 { setHover(row + offset(t)) }
        else if hoverRow >= 0, place(hoverRow).table === t { setHover(-1) }   // the mouse left this table, not just entered the other
    }

    private func setHover(_ row: Int) {
        guard row != hoverRow else { return }
        for (r, on) in [(hoverRow, false), (row, true)] where rows.indices.contains(r) && rows[r].clip != nil {
            let p = place(r)
            (p.table.rowView(atRow: p.row, makeIfNecessary: false) as? CardRow)?.hovered = on
            (p.table.view(atColumn: 0, row: p.row, makeIfNecessary: false) as? ClipCell)?.hovered = on
        }
        hoverRow = row
        updatePreview()
    }

    private func updatePreview() {
        let sel = selectedRows
        let row = hoverRow >= 0 ? hoverRow : (sel.count == 1 ? sel.first! : -1)
        guard isVisible, rows.indices.contains(row), let c = rows[row].clip, c.kind == .image else { return preview.hide() }
        let p = place(row)
        let r = convertToScreen(p.table.convert(p.table.rect(ofRow: p.row), to: nil))
        preview.show(store.imageURL(c), caption: ClipCell.details(c), beside: self, level: r.midY)
    }

    // ---------- actions ----------
    private func copySelected(plain: Bool = false) {
        let s = selected
        guard !s.isEmpty else { return }
        let ok = s.count == 1 ? clipboard.copy(s[0], plain: plain) : clipboard.copyTogether(s, plain: plain)
        if ok { hide() } else { NSSound.beep() }
    }

    private func deleteSelected() {
        guard let first = selectedRows.first, !selected.isEmpty else { return }
        store.remove(Set(selected.map(\.id)))
        reload()
        let clips = rows.indices.filter { rows[$0].clip != nil }
        if let next = clips.first(where: { $0 >= first }) ?? clips.last { select(next) }
    }

    /// Pins the entries, or unpins them if all are pinned already.
    private func togglePin(_ clips: [Clip]) {
        guard let first = clips.first else { return }
        store.setPinned(clips.map(\.id), !clips.allSatisfy { $0.pinnedAt != nil })
        reload(select: first.id)
    }

    private func edit(_ c: Clip) {
        guard c.kind == .text else { return }
        hide()
        actions?.popupEdit(c)
    }

    private func move(_ delta: Int, extend: Bool = false) {
        let clips = rows.indices.filter { rows[$0].clip != nil }
        guard !clips.isEmpty else { return }
        let sel = selectedRows
        let from = extend ? (cursorRow ?? sel.last) : (delta < 0 ? sel.first : sel.last)
        let i = from.flatMap { clips.firstIndex(of: $0) } ?? clips.count - 1
        let to = clips[max(0, min(clips.count - 1, i + delta))]
        if extend, let anchor = anchorRow ?? sel.first {
            select(IndexSet(clips.filter { (min(anchor, to)...max(anchor, to)).contains($0) }), show: to)
            anchorRow = anchor
            cursorRow = to
        } else {
            anchorRow = nil
            cursorRow = nil
            select(to)
        }
    }

    private func setTab(_ i: Int) {
        let n = Tab.allCases.count
        filter = Tab(rawValue: (i % n + n) % n)!
        reload()
    }

    @objc private func tabClicked() { setTab(tabs.selectedSegment) }
    @objc private func toggleSort() { newestFirst.toggle(); reload() }
    @objc private func doubleClicked(_ t: NSTableView) {
        // a fast second click on the pin button lands on whatever row has moved under it
        guard Date().timeIntervalSince(pinClick) > NSEvent.doubleClickInterval else { return }
        if t.clickedRow >= 0, rows[t.clickedRow + offset(t)].clip != nil { copySelected() }
    }

    @objc private func showMenu() {
        actions?.popupMenu().popUp(positioning: nil, at: NSPoint(x: 0, y: gear.bounds.height + 4), in: gear)
    }

    func controlTextDidChange(_ n: Notification) { reload() }

    // ---------- keys (the search field always has the focus) ----------
    override func sendEvent(_ e: NSEvent) {
        if e.type == .keyDown, handleKey(e) { return }
        super.sendEvent(e)
    }

    override func performKeyEquivalent(with e: NSEvent) -> Bool {
        (e.type == .keyDown && handleKey(e)) || super.performKeyEquivalent(with: e)
    }

    func handleKey(_ e: NSEvent) -> Bool {
        if (firstResponder as? NSTextView)?.hasMarkedText() == true { return false }   // composing a character
        let mods = e.modifierFlags.intersection([.command, .option, .control, .shift])
        let page = max(1, Int(scroll.bounds.height / 54) - 1)
        switch (Int(e.keyCode), mods) {
        case (kVK_Escape, []):
            if search.stringValue.isEmpty { hide() } else { search.stringValue = ""; reload() }
        case (kVK_Return, []), (kVK_ANSI_KeypadEnter, []): copySelected()
        case (kVK_UpArrow, []): move(-1)
        case (kVK_DownArrow, []): move(1)
        case (kVK_UpArrow, .shift): move(-1, extend: true)
        case (kVK_DownArrow, .shift): move(1, extend: true)
        case (kVK_PageUp, []): move(-page)
        case (kVK_PageDown, []): move(page)
        case (kVK_UpArrow, .command), (kVK_Home, []): move(-100_000)
        case (kVK_DownArrow, .command), (kVK_End, []): move(100_000)
        case (kVK_F2, []): if let c = selected.first { edit(c) }
        case (kVK_Delete, .command): deleteSelected()
        case (kVK_ForwardDelete, []) where search.stringValue.isEmpty: deleteSelected()
        case (kVK_Tab, .control): setTab(filter.rawValue + 1)
        case (kVK_Tab, [.control, .shift]): setTab(filter.rawValue - 1)
        case (kVK_ANSI_1, .command): setTab(0)
        case (kVK_ANSI_2, .command): setTab(1)
        case (kVK_ANSI_3, .command): setTab(2)
        case (kVK_ANSI_4, .command): setTab(3)
        default:
            // letters as they are with ⌘ held, so they also work on a Cyrillic layout
            switch (e.characters(byApplyingModifiers: .command)?.lowercased(), mods) {
            case ("c", .command): copySelected()
            case ("c", [.command, .shift]): copySelected(plain: true)
            case ("e", .command): if let c = selected.first { edit(c) }
            case ("p", .command): togglePin(selected)
            case ("f", .command): makeFirstResponder(search)
            default: return false
            }
        }
        return true
    }

    // ---------- context menu ----------
    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        let t = menu === pinTable.menu ? pinTable : table
        guard t.clickedRow >= 0 else { return }
        let row = t.clickedRow + offset(t)
        guard rows.indices.contains(row), rows[row].clip != nil else { return }
        if !selectedRows.contains(row) { select(row) }
        let s = selected, n = s.count
        guard let c = s.first else { return }
        if n > 1 {
            menu.add(L.t("Копіювати разом (\(n))", "Copy together (\(n))"), "doc.on.doc", key: "c") { [weak self] in self?.copySelected() }
            menu.add(L.t("Разом як звичайний текст", "Together as plain text"), "textformat", key: "C") { [weak self] in self?.copySelected(plain: true) }
        } else {
            menu.add(L.t("Копіювати", "Copy"), "doc.on.doc", key: "c") { [weak self] in self?.copySelected() }
            if c.kind == .text, c.hasFormatting {
                menu.add(L.t("Копіювати як звичайний текст", "Copy as plain text"), "textformat", key: "C") { [weak self] in self?.copySelected(plain: true) }
            }
            if c.kind == .text { menu.add(L.t("Редагувати…", "Edit…"), "pencil", key: "e") { [weak self] in self?.edit(c) } }
            if let u = URL(string: c.url), !c.url.isEmpty {
                menu.add(L.t("Відкрити посилання", "Open link"), "globe") { [weak self] in self?.hide(); NSWorkspace.shared.open(u) }
                menu.add(L.t("Копіювати посилання", "Copy link"), "link") { [weak self] in self?.clipboard.writeText(c.url); self?.hide() }
            }
            if c.kind != .text {
                let urls = c.kind == .image ? [store.imageURL(c)] : c.paths.map { URL(fileURLWithPath: $0) }
                menu.add(L.t("Показати у Finder", "Show in Finder"), "folder") { [weak self] in self?.hide(); NSWorkspace.shared.activateFileViewerSelecting(urls) }
            }
        }
        let unpin = s.allSatisfy { $0.pinnedAt != nil }
        menu.add((unpin ? L.t("Відкріпити", "Unpin") : L.t("Закріпити", "Pin")) + (n > 1 ? " (\(n))" : ""), unpin ? "pin.slash" : "pin", key: "p") { [weak self] in self?.togglePin(s) }
        menu.addItem(.separator())
        menu.add(n > 1 ? L.t("Видалити (\(n))", "Delete (\(n))") : L.t("Видалити", "Delete"), "trash", key: "\u{8}") { [weak self] in self?.deleteSelected() }
    }
}

// ---------- pieces of the list ----------

/// The search field keeps the keyboard focus; the list only takes clicks.
final class ListTable: NSTableView {
    var onHover: (Int) -> Void = { _ in }
    var onPress: (NSEvent) -> Bool = { _ in false }

    override var acceptsFirstResponder: Bool { false }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.filter { $0.owner === self && $0.userInfo?["hover"] != nil }.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseMoved, .mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self, userInfo: ["hover": true]))
    }

    override func mouseMoved(with e: NSEvent) { onHover(row(at: convert(e.locationInWindow, from: nil))) }
    override func mouseExited(with e: NSEvent) { onHover(-1) }

    override func mouseDown(with e: NSEvent) {
        if !onPress(e) { super.mouseDown(with: e) }
    }
}

/// Selected row: a raised card with an accent outline. Hovered row: a faint one.
final class CardRow: NSTableRowView {
    var hovered = false { didSet { needsDisplay = true } }
    override var isSelected: Bool { didSet { needsDisplay = true } }
    override var interiorBackgroundStyle: NSView.BackgroundStyle { .normal }
    override func drawSelection(in dirtyRect: NSRect) {}

    override func drawBackground(in dirtyRect: NSRect) {
        guard isSelected || hovered else { return }
        let p = NSBezierPath(roundedRect: bounds.insetBy(dx: 8.5, dy: 2.5), xRadius: 11, yRadius: 11)
        (isSelected ? NSColor.controlAccentColor.withAlphaComponent(Look.selection) : NSColor.labelColor.withAlphaComponent(0.05)).setFill()
        p.fill()
        if isSelected {
            NSColor.controlAccentColor.withAlphaComponent(0.8).setStroke()
            p.stroke()
        }
    }
}

/// Title above the pinned entries or above a day.
final class TitleCell: NSView {
    private let label = NSTextField(labelWithString: "")

    init(_ title: String) {
        super.init(frame: .zero)
        label.stringValue = title
        label.font = .systemFont(ofSize: 11, weight: .semibold)
        label.textColor = Look.secondary
        addSubview(label)
    }

    required init?(coder: NSCoder) { nil }

    static func day(_ d: Date) -> String {
        let cal = Calendar.current
        if cal.isDateInToday(d) { return L.t("Сьогодні", "Today") }
        if cal.isDateInYesterday(d) { return L.t("Вчора", "Yesterday") }
        let f = DateFormatter()
        f.locale = L.locale
        f.dateFormat = cal.isDate(d, equalTo: Date(), toGranularity: .year) ? "d MMMM" : "d MMMM yyyy"
        return f.string(from: d)
    }

    override func layout() {
        super.layout()
        label.sizeToFit()
        label.setFrameOrigin(NSPoint(x: 18, y: 4))
    }

    override func draw(_ dirtyRect: NSRect) {
        Look.line.setFill()
        let x = label.frame.maxX + 8
        NSRect(x: x, y: label.frame.midY, width: max(0, bounds.width - x - 18), height: 1).fill()
    }
}

final class LineView: NSView {
    override func draw(_ dirtyRect: NSRect) {
        Look.line.setFill()
        bounds.fill()
    }
}

final class ClipCell: NSView {
    var onEdit: () -> Void = {}
    var onPin: () -> Void = {}
    /// The pin button is always there on pinned entries, on others under the mouse.
    var hovered = false { didSet { pin.isHidden = !hovered && !pinned; needsLayout = true } }
    private let pinned: Bool
    private let pin: PinView
    private let tile: TileView
    private let main = NSTextField(labelWithString: "")
    private let meta = NSTextField(labelWithString: "")
    private let time = NSTextField(labelWithString: "")
    private let ago = NSTextField(labelWithString: "")

    init(_ c: Clip, image: URL?) {
        tile = TileView(c, image: image)
        pinned = c.pinnedAt != nil
        pin = PinView(pinned: pinned)
        super.init(frame: .zero)
        pin.isHidden = !pinned
        pin.onClick = { [weak self] in self?.onPin() }
        tile.onClick = { [weak self] in self?.onEdit() }
        main.stringValue = c.oneLine
        main.font = .systemFont(ofSize: 13, weight: c.used ? .bold : .regular)
        meta.stringValue = c.source
        meta.font = .systemFont(ofSize: 11)
        meta.textColor = Look.secondary
        time.stringValue = Self.format(c.time, "HH:mm")
        time.font = .monospacedDigitSystemFont(ofSize: 13, weight: .semibold)
        ago.stringValue = Self.ago(c.time)
        // pinned entries have no day title above them, so older ones show the day under the time
        if pinned, ago.stringValue.isEmpty { ago.stringValue = Self.shortDay(c.time) }
        ago.font = .systemFont(ofSize: 11)
        ago.textColor = Look.secondary
        for l in [main, meta] {
            l.lineBreakMode = .byTruncatingTail
            l.cell?.truncatesLastVisibleLine = true
        }
        for l in [time, ago] { l.alignment = .right }
        for v in [tile, main, meta, time, ago, pin] { addSubview(v) }
        if c.kind != .image {
            let t = c.text.trimmingCharacters(in: .whitespacesAndNewlines)
            toolTip = (t.count > 200 ? t.prefix(200) + "…" : t) + "\n\n" + Self.details(c)
        }
        setAccessibilityElement(true)
        setAccessibilityRole(.staticText)
        setAccessibilityLabel("\(c.oneLine), \(c.source), \(time.stringValue)")
    }

    required init?(coder: NSCoder) { nil }

    static func format(_ d: Date, _ f: String) -> String {
        let df = DateFormatter()
        df.locale = L.locale
        df.dateFormat = f
        return df.string(from: d)
    }

    static func ago(_ d: Date, now: Date = Date()) -> String {
        let s = now.timeIntervalSince(d)
        guard s >= 0, s < 3600 else { return "" }
        return s < 60 ? L.t("щойно", "just now") : L.t("\(Int(s / 60)) хв тому", "\(Int(s / 60)) min ago")
    }

    static func shortDay(_ d: Date) -> String {
        let cal = Calendar.current
        if cal.isDateInToday(d) { return "" }
        if cal.isDateInYesterday(d) { return L.t("вчора", "yesterday") }
        return format(d, cal.isDate(d, equalTo: Date(), toGranularity: .year) ? "d MMM" : "dd.MM.yyyy")
    }

    /// Time · app · link, for tooltips and the image preview.
    static func details(_ c: Clip) -> String {
        [format(c.time, "dd.MM.yyyy HH:mm"), c.app, String((c.url.isEmpty ? c.title ?? "" : c.url).prefix(120))].filter { !$0.isEmpty }.joined(separator: "  ·  ")
    }

    override func layout() {
        super.layout()
        let h = bounds.height, right: CGFloat = 84
        tile.frame = NSRect(x: 16, y: (h - 38) / 2, width: 38, height: 38)
        let tx = bounds.width - right - 18
        // the button goes left of the longest time text, so it doesn't jump between rows
        pin.frame = NSRect(x: tx - 14, y: (h - 24) / 2, width: 24, height: 24)
        let x: CGFloat = 64, w = max(20, (pin.isHidden ? tx - 8 : pin.frame.minX - 4) - x)
        main.frame = NSRect(x: x, y: h / 2, width: w, height: 18)
        meta.frame = NSRect(x: x, y: h / 2 - 17, width: w, height: 16)
        time.frame = NSRect(x: tx, y: ago.stringValue.isEmpty ? (h - 18) / 2 : h / 2, width: right, height: 18)
        ago.frame = NSRect(x: tx, y: h / 2 - 17, width: right, height: 16)
    }
}

/// Icon of the entry or a square thumbnail. On a text entry it turns into a pencil under the mouse; a click opens the editor.
final class TileView: NSView {
    var onClick: () -> Void = {}
    private let editable: Bool
    private let symbol: String
    private let color: NSColor
    private var thumb: NSImage?
    private var hovered = false { didSet { needsDisplay = true } }
    private static let cache = NSCache<NSURL, NSImage>()

    init(_ c: Clip, image: URL?) {
        editable = c.kind == .text
        switch c.kind {
        case .image: symbol = "photo"; color = .systemGreen
        case .files: symbol = "folder"; color = .systemOrange
        case .text: symbol = c.isLink ? "link" : "text.alignleft"; color = c.isLink ? .systemBlue : .labelColor
        }
        super.init(frame: .zero)
        if editable { toolTip = L.t("Редагувати  (F2)", "Edit  (F2)") }
        if let image { thumb = Self.thumbnail(image) }
    }

    required init?(coder: NSCoder) { nil }

    private static func thumbnail(_ url: URL) -> NSImage? {
        if let hit = cache.object(forKey: url as NSURL) { return hit }
        let opts = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceThumbnailMaxPixelSize: 240] as [CFString: Any]
        guard let src = CGImageSourceCreateWithURL(url as CFURL, nil),
              let cg = CGImageSourceCreateThumbnailAtIndex(src, 0, opts as CFDictionary) else { return nil }
        let side = min(cg.width, cg.height)
        let square = cg.cropping(to: CGRect(x: (cg.width - side) / 2, y: (cg.height - side) / 2, width: side, height: side)) ?? cg
        let img = NSImage(cgImage: square, size: NSSize(width: 38, height: 38))
        cache.setObject(img, forKey: url as NSURL)
        return img
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        if editable { addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self)) }
    }

    override func mouseEntered(with e: NSEvent) { hovered = true }
    override func mouseExited(with e: NSEvent) { hovered = false }
    override func resetCursorRects() { if editable { addCursorRect(bounds, cursor: .pointingHand) } }
    override func acceptsFirstMouse(for e: NSEvent?) -> Bool { true }
    override func mouseDown(with e: NSEvent) { if editable, e.modifierFlags.intersection([.command, .shift]).isEmpty { onClick() } else { super.mouseDown(with: e) } }

    override func draw(_ dirtyRect: NSRect) {
        let r = bounds.insetBy(dx: 0.5, dy: 0.5)
        let p = NSBezierPath(roundedRect: r, xRadius: 9, yRadius: 9)
        if let thumb {
            NSGraphicsContext.saveGraphicsState()
            p.addClip()
            thumb.draw(in: bounds)
            NSGraphicsContext.restoreGraphicsState()
        } else {
            color.withAlphaComponent(color == .labelColor ? (hovered ? 0.2 : 0.1) : (hovered ? 0.4 : 0.25)).setFill()
            p.fill()
            let cfg = NSImage.SymbolConfiguration(pointSize: 16, weight: .medium).applying(.init(paletteColors: [.labelColor]))
            if let img = NSImage(systemSymbolName: hovered ? "pencil" : symbol, accessibilityDescription: nil)?.withSymbolConfiguration(cfg) {
                img.draw(in: NSRect(x: bounds.midX - img.size.width / 2, y: bounds.midY - img.size.height / 2, width: img.size.width, height: img.size.height))
            }
        }
        Look.line.setStroke()
        p.stroke()
    }
}

/// Pins or unpins the entry.
final class PinView: NSView {
    var onClick: () -> Void = {}
    private let pinned: Bool
    private var hovered = false { didSet { needsDisplay = true } }

    init(pinned: Bool) {
        self.pinned = pinned
        super.init(frame: .zero)
        toolTip = pinned ? L.t("Відкріпити  (⌘P)", "Unpin  (⌘P)") : L.t("Закріпити вгорі  (⌘P)", "Pin to the top  (⌘P)")
        setAccessibilityElement(true)
        setAccessibilityRole(.button)
        setAccessibilityLabel(pinned ? L.t("Відкріпити", "Unpin") : L.t("Закріпити", "Pin"))
    }

    required init?(coder: NSCoder) { nil }

    override func accessibilityPerformPress() -> Bool { onClick(); return true }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self))
    }

    override func mouseEntered(with e: NSEvent) { hovered = true }
    override func mouseExited(with e: NSEvent) { hovered = false }
    override func resetCursorRects() { addCursorRect(bounds, cursor: .pointingHand) }
    override func acceptsFirstMouse(for e: NSEvent?) -> Bool { true }
    override func mouseDown(with e: NSEvent) { if e.clickCount == 1 { onClick() } }

    override func draw(_ dirtyRect: NSRect) {
        if hovered {
            NSColor.labelColor.withAlphaComponent(0.12).setFill()
            NSBezierPath(ovalIn: bounds).fill()
        }
        let cfg = NSImage.SymbolConfiguration(pointSize: 12, weight: .medium).applying(.init(paletteColors: [pinned || hovered ? .labelColor : Look.secondary]))
        let symbol = pinned ? (hovered ? "pin.slash" : "pin.fill") : "pin"
        if let img = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)?.withSymbolConfiguration(cfg) {
            img.draw(in: NSRect(x: bounds.midX - img.size.width / 2, y: bounds.midY - img.size.height / 2, width: img.size.width, height: img.size.height))
        }
    }
}

/// Large picture beside the list.
@MainActor
final class PreviewPanel: NSPanel {
    private let picture = NSImageView()
    private let caption = NSTextField(labelWithString: "")
    private var shown: URL?

    init() {
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
        ignoresMouseEvents = true
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        level = .floating
        let back = Backdrop()
        back.wantsLayer = true
        back.layer?.cornerRadius = 12
        back.layer?.masksToBounds = true
        contentView = back
        picture.imageScaling = .scaleProportionallyDown
        caption.font = .systemFont(ofSize: 11)
        caption.textColor = Look.secondary
        caption.lineBreakMode = .byTruncatingMiddle
        back.addSubview(picture)
        back.addSubview(caption)
    }

    func hide() {
        guard shown != nil else { return }
        shown = nil
        parent?.removeChildWindow(self)
        orderOut(nil)
        picture.image = nil
    }

    func show(_ url: URL, caption text: String, beside w: NSWindow, level y: CGFloat) {
        guard shown != url else { return }
        guard let img = NSImage(contentsOf: url), let area = w.screen?.visibleFrame, img.size.width > 0, img.size.height > 0 else { return hide() }
        let right = area.maxX - w.frame.maxX, left = w.frame.minX - area.minX
        let room = max(right, left) - 28
        guard room > 120 else { return hide() }
        let k = min(1, min(room, 520) / img.size.width, 520 / img.size.height)
        let iw = max(img.size.width * k, 1), ih = max(img.size.height * k, 1)
        let size = NSSize(width: max(iw, min(260, room)) + 16, height: ih + 38)
        let x = right >= left ? w.frame.maxX + 8 : w.frame.minX - 8 - size.width
        let oy = max(area.minY, min(y - size.height / 2, area.maxY - size.height))
        setFrame(NSRect(origin: NSPoint(x: x, y: oy), size: size), display: false)
        picture.frame = NSRect(x: 8, y: 30, width: size.width - 16, height: ih)
        picture.image = img
        caption.frame = NSRect(x: 10, y: 8, width: size.width - 20, height: 15)
        caption.stringValue = text
        if shown == nil { w.addChildWindow(self, ordered: .above) }
        shown = url
        invalidateShadow()
    }
}

// ---------- menus ----------

/// Menu item that runs a closure.
final class ActionItem: NSMenuItem {
    private let run: @MainActor () -> Void

    init(_ title: String, _ symbol: String?, key: String, run: @escaping @MainActor () -> Void) {
        self.run = run
        super.init(title: title, action: #selector(fire), keyEquivalent: key)
        target = self
        if let symbol { image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil) }
    }

    required init(coder: NSCoder) { fatalError() }

    @MainActor @objc private func fire() { run() }
}

extension NSMenu {
    @discardableResult
    func add(_ title: String, _ symbol: String? = nil, key: String = "", checked: Bool = false, run: @escaping @MainActor () -> Void) -> NSMenuItem {
        let i = ActionItem(title, symbol, key: key, run: run)
        i.state = checked ? .on : .off
        addItem(i)
        return i
    }
}
