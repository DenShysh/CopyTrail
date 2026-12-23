import AppKit

/// Colours of the list. Text never uses the system accent colour (it may be purple, yellow…), and the glass behind it
/// is tinted, so the text stays readable over any wallpaper in both light and dark mode.
enum Look {
    static let secondary = NSColor.labelColor.withAlpha(0.72)
    static let line = NSColor.labelColor.withAlpha(0.2)
    static let tint: CGFloat = 0.92
    static let selection: CGFloat = 0.15   // accent colour behind a selected row
}

extension NSColor {
    /// Like withAlphaComponent, but still follows light and dark mode.
    func withAlpha(_ a: CGFloat) -> NSColor {
        NSColor(name: nil) { look in
            var c = self
            look.performAsCurrentDrawingAppearance { c = self.usingColorSpace(.sRGB) ?? self }
            return c.withAlphaComponent(a)
        }
    }
}

/// Blurred glass with a window-coloured tint. Content goes on top of the blur, not inside it:
/// inside, macOS blends the text with whatever is behind the window.
final class Backdrop: NSView {
    private final class Tint: NSView {
        override func draw(_ dirtyRect: NSRect) {
            NSColor.windowBackgroundColor.withAlphaComponent(Look.tint).setFill()
            dirtyRect.fill()
        }
    }

    init() {
        super.init(frame: NSRect(x: 0, y: 0, width: 100, height: 100))
        let glass = NSVisualEffectView()
        glass.material = .popover
        glass.state = .active
        for v in [glass, Tint()] {
            v.frame = bounds
            v.autoresizingMask = [.width, .height]
            addSubview(v)
        }
    }

    required init?(coder: NSCoder) { nil }
}
