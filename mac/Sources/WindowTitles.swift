import AppKit
import ApplicationServices

/// Optional: remembers the title of the window something was copied from.
/// Off by default, because macOS gives window titles only to apps with the Accessibility permission.
/// Nothing else is read through that permission.
@MainActor
enum WindowTitles {
    static var enabled: Bool {
        get { UserDefaults.standard.bool(forKey: "WindowTitles") }
        set { UserDefaults.standard.set(newValue, forKey: "WindowTitles") }
    }

    static var allowed: Bool { AXIsProcessTrusted() }

    /// Shows the system request, which leads to Privacy & Security > Accessibility.
    static func askPermission() {
        _ = AXIsProcessTrustedWithOptions([kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary)
    }

    static func current(of pid: pid_t) -> String? {
        guard enabled, allowed else { return nil }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.3)   // a hung app must not hang CopyTrail
        var window: CFTypeRef?, title: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &window) == .success,
              let window, CFGetTypeID(window) == AXUIElementGetTypeID() else { return nil }
        let element = window as! AXUIElement
        AXUIElementSetMessagingTimeout(element, 0.3)
        guard AXUIElementCopyAttributeValue(element, kAXTitleAttribute as CFString, &title) == .success,
              let s = title as? String, !s.isEmpty else { return nil }
        return String(s.prefix(500))
    }
}
