using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Foundation;

namespace Pasteboard
{
    /// <summary>
    /// The Microsoft Store (MSIX) build. Inside a package the install folder is read-only, HKCU\...\Run writes are
    /// virtualized (so they never start anything) and %LOCALAPPDATA% is redirected to a private copy that Explorer
    /// can't see. Autostart therefore goes through the package's StartupTask ("CopyTrailStartup" in the manifest) and
    /// data lives in the package's own LocalFolder. The plain exe/NSIS build is unchanged.
    /// </summary>
    static class Packaged
    {
        public const string StartupTaskId = "CopyTrailStartup";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder name);

        static readonly Lazy<string> family = new Lazy<string>(() =>
        {
            try
            {
                int len = 0;
                if (GetCurrentPackageFamilyName(ref len, null) == 15700) return null; // APPMODEL_ERROR_NO_PACKAGE
                var sb = new StringBuilder(len);
                return GetCurrentPackageFamilyName(ref len, sb) == 0 ? sb.ToString() : null;
            }
            catch { return null; } // Windows 7/8: no such API
        });

        public static bool IsPackaged => family.Value != null;
        public static string FamilyName => family.Value;

        /// <summary>The package's LocalFolder (a real folder Explorer can open), or null.</summary>
        public static string LocalFolder
        {
            get
            {
                if (!IsPackaged) return null;
                try { return Windows.Storage.ApplicationData.Current.LocalFolder.Path; }
                catch { return null; }
            }
        }

        static T Wait<T>(IAsyncOperation<T> op)
        {
            var tcs = new TaskCompletionSource<T>();
            op.Completed = (o, s) =>
            {
                if (s == AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
                else tcs.TrySetException(o.ErrorCode ?? new Exception(s.ToString()));
            };
            if (!tcs.Task.Wait(5000)) throw new TimeoutException();
            return tcs.Task.Result;
        }

        static StartupTask Task() => Wait(StartupTask.GetAsync(StartupTaskId));

        public static bool StartupEnabled
        {
            get
            {
                try { var s = Task().State; return s == StartupTaskState.Enabled || s == StartupTaskState.EnabledByPolicy; }
                catch { return false; }
            }
        }

        /// <summary>Turns autostart on or off. Returns false when Windows won't allow it
        /// (the user turned it off in Settings → Startup apps, or a policy does).</summary>
        public static bool SetStartup(bool on)
        {
            var t = Task();
            if (!on) { t.Disable(); return true; }
            var s = Wait(t.RequestEnableAsync());
            return s == StartupTaskState.Enabled || s == StartupTaskState.EnabledByPolicy;
        }
    }
}
