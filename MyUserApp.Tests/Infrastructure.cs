using FellowOakDicom;
using HarmonyLib;
using SkiaSharp;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MyUserApp.Tests
{
    /// <summary>
    /// Runs before any test touches the app's singletons: isolates the process working
    /// directory (the app reads users.json etc. relative to CWD) and installs Harmony seams.
    /// </summary>
    internal static class TestBootstrap
    {
        public static string DataDir { get; private set; }
        public static string ScratchDir { get; private set; }

        [ModuleInitializer]
        internal static void Init()
        {
            string root = Path.Combine(AppContext.BaseDirectory, "testdata");
            if (Directory.Exists(root))
            {
                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(root, true);
            }
            DataDir = Path.Combine(root, "cwd");
            ScratchDir = Path.Combine(root, "scratch");
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(ScratchDir);
            // the app's data folder (users, reports, options, report images, exports) for the whole test run
            Environment.SetEnvironmentVariable("MYUSERAPP_DATA_ROOT", DataDir);
            Directory.SetCurrentDirectory(DataDir);
            // keep the app's %TEMP% files inside the test folder
            var tmp = Path.Combine(root, "tmp");
            Directory.CreateDirectory(tmp);
            Environment.SetEnvironmentVariable("TMP", tmp);
            Environment.SetEnvironmentVariable("TEMP", tmp);
            Seams.Install();
            // same fo-dicom set-up as App.xaml.cs
            MyUserApp.App.ConfigureDicom();
        }
    }

    /// <summary>Harmony detours for modal / external calls the app makes directly.</summary>
    public static class Seams
    {
        public record Box(string Text, string Caption, MessageBoxButton Button);
        public static readonly List<Box> Boxes = new();
        public static readonly Queue<MessageBoxResult> NextBoxResults = new();
        public static readonly List<ProcessStartInfo> Started = new();
        public static string[] NextOpenFiles;
        public static string NextSaveFile;
        public static string NextFolder;
        public static int DialogCalls;

        public static void Reset()
        {
            Boxes.Clear(); NextBoxResults.Clear(); Started.Clear();
            NextOpenFiles = null; NextSaveFile = null; NextFolder = null; DialogCalls = 0;
        }

        public static void Install()
        {
            var h = new Harmony("myuserapp.tests.seams");
            var showCore = typeof(MessageBox).GetMethod("ShowCore", BindingFlags.NonPublic | BindingFlags.Static);
            h.Patch(showCore, prefix: new HarmonyMethod(typeof(Seams), nameof(ShowCorePrefix)));
            var showDialog = typeof(Microsoft.Win32.CommonDialog).GetMethod("ShowDialog", Type.EmptyTypes);
            h.Patch(showDialog, prefix: new HarmonyMethod(typeof(Seams), nameof(ShowDialogPrefix)));
            var names = typeof(Microsoft.Win32.FileDialog).GetProperty("FileNames").GetGetMethod();
            h.Patch(names, postfix: new HarmonyMethod(typeof(Seams), nameof(FileNamesPostfix)));
            var start = typeof(Process).GetMethod("Start", new[] { typeof(ProcessStartInfo) });
            h.Patch(start, prefix: new HarmonyMethod(typeof(Seams), nameof(StartPrefix)));
        }

        static bool ShowCorePrefix(string messageBoxText, string caption, MessageBoxButton button, ref MessageBoxResult __result)
        {
            Boxes.Add(new Box(messageBoxText, caption, button));
            __result = NextBoxResults.Count > 0 ? NextBoxResults.Dequeue()
                     : button == MessageBoxButton.OK ? MessageBoxResult.OK : MessageBoxResult.Yes;
            return false;
        }

        static bool ShowDialogPrefix(Microsoft.Win32.CommonDialog __instance, ref bool? __result)
        {
            DialogCalls++;
            if (__instance is Microsoft.Win32.OpenFileDialog ofd && NextOpenFiles != null)
            {
                // FileNames has no public setter: a getter postfix returns the scripted list.
                FakeNames.AddOrUpdate(ofd, NextOpenFiles);
                __result = true;
            }
            else if (__instance is Microsoft.Win32.SaveFileDialog sfd && NextSaveFile != null)
            {
                sfd.FileName = NextSaveFile;
                __result = true;
            }
            else if (__instance is Microsoft.Win32.OpenFolderDialog fd && NextFolder != null)
            {
                fd.FolderName = NextFolder;
                __result = true;
            }
            else __result = false;
            return false;
        }

        static readonly ConditionalWeakTable<object, string[]> FakeNames = new();
        static void FileNamesPostfix(Microsoft.Win32.FileDialog __instance, ref string[] __result)
        {
            if (FakeNames.TryGetValue(__instance, out var n)) __result = (string[])n.Clone();
        }

        static bool StartPrefix(ProcessStartInfo startInfo, ref Process __result)
        {
            Started.Add(startInfo);
            __result = null;
            return false;
        }
    }

    /// <summary>Runs a test body on an STA thread with a WPF Dispatcher pumping.</summary>
    public static class Sta
    {
        public static List<Exception> DispatcherUnhandled { get; } = new();

        public static void Run(Func<Task> body, int timeoutMs = 60000)
        {
            Exception failure = null;
            var t = new Thread(() =>
            {
                var disp = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(disp));
                disp.UnhandledException += (s, e) => { DispatcherUnhandled.Add(e.Exception); e.Handled = true; };
                var frame = new DispatcherFrame();
                disp.BeginInvoke(new Action(async () =>
                {
                    try { await body(); }
                    catch (Exception ex) { failure = ex; }
                    finally { frame.Continue = false; }
                }));
                Dispatcher.PushFrame(frame);
                disp.InvokeShutdown();
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            if (!t.Join(timeoutMs)) throw new TimeoutException("STA test body timed out");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        public static void Run(Action body) => Run(() => { body(); return Task.CompletedTask; });

        public static async Task WaitUntil(Func<bool> cond, int timeoutMs = 10000)
        {
            var sw = Stopwatch.StartNew();
            while (!cond())
            {
                if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("condition not met");
                await Task.Delay(20);
            }
        }
    }

    public static class Priv
    {
        const BindingFlags F = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
        public static T Get<T>(object o, string name) => (T)o.GetType().GetField(name, F).GetValue(o);
        public static void Set(object o, string name, object v) => o.GetType().GetField(name, F).SetValue(o, v);
        public static object Call(object o, string name, params object[] args) => o.GetType().GetMethod(name, F).Invoke(o, args);
        public static Task CallAsync(object o, string name, params object[] args) => (Task)Call(o, name, args);
    }

    /// <summary>Generates dummy images inside the sandbox only.</summary>
    public static class Img
    {
        public static string Make(string dir, string fileName, int w, int h, SKColor color, SKEncodedImageFormat fmt = SKEncodedImageFormat.Jpeg)
        {
            Directory.CreateDirectory(dir);
            using var bmp = new SKBitmap(w, h);
            using (var c = new SKCanvas(bmp)) c.Clear(color);
            using var data = SKImage.FromBitmap(bmp).Encode(fmt, 95);
            var path = Path.Combine(dir, fileName);
            File.WriteAllBytes(path, data.ToArray());
            return path;
        }

        public static string NewDir(string name)
        {
            var d = Path.Combine(TestBootstrap.ScratchDir, name + "_" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(d);
            return d;
        }

        public static SKColor Pixel(string path, int x, int y)
        {
            using var b = SKBitmap.Decode(path);
            return b.GetPixel(x, y);
        }

        public static bool Near(SKColor a, SKColor b, int tol = 40) =>
            Math.Abs(a.Red - b.Red) <= tol && Math.Abs(a.Green - b.Green) <= tol && Math.Abs(a.Blue - b.Blue) <= tol;
    }
}
