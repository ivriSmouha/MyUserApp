// File: MyUserApp/App.xaml.cs

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.NativeCodec;
using MyUserApp.Services;

namespace MyUserApp
{
    public partial class App : Application
    {
        private static Mutex _singleInstance;

        public App()
        {
            // M15: nothing ends the app silently; every unexpected error is logged with its context, and the user is told
            DispatcherUnhandledException += (_, e) =>
            {
                AppLog.Error("Unhandled error on the UI thread", e.Exception);
                ShowCrashMessage(e.Exception);
                e.Handled = true;          // the app keeps running; the user can save their work
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                AppLog.Error("Unobserved background task error", e.Exception);
                e.SetObserved();
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                AppLog.Error("Unhandled error (the app is closing)", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()));
            ConfigureDicom();
        }

        /// <summary>
        /// fo-dicom set-up for the whole process (also called by the tests). R4-L3: the codec package the app ships is
        /// switched on, so compressed DICOM (JPEG-LS, JPEG 2000, ...) opens in the editor and in the detector.
        /// </summary>
        public static void ConfigureDicom()
        {
            new DicomSetupBuilder()
                .RegisterServices(s => s.AddFellowOakDicom()
                                        .AddImageManager<RawImageManager>()
                                        .AddTranscoderManager<NativeTranscoderManager>())
                .Build();
        }

        internal static void ShowCrashMessage(Exception ex)
        {
            try
            {
                MessageBox.Show("אירעה שגיאה לא צפויה. העבודה שלא נשמרה עדיין פתוחה - מומלץ לשמור.\n" +
                                "An unexpected error occurred. Your unsaved work is still open: please save it.\n\n" +
                                $"{ex.GetType().Name}: {ex.Message}\n\nDetails: {AppLog.CurrentFile}",
                                "MyUserApp", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception) { }
        }

        /// <summary>
        /// M16: the app's claim on a data folder, or null when another copy (any Windows account on this computer) already
        /// uses it. Dispose the returned mutex to give the claim up.
        /// </summary>
        internal static Mutex ClaimInstance(string dataRoot)
        {
            string name = "Global\\MyUserApp-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(dataRoot).TrimEnd('\\').ToLowerInvariant())))[..16];
            Mutex m;
            bool first;
            try { m = new Mutex(true, name, out first); }
            catch (UnauthorizedAccessException) { return null; }     // created by another Windows account: it is in use
            if (first) return m;
            m.Dispose();
            return null;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // M16: one app at a time per data folder (two copies would overwrite each other's saves)
            _singleInstance = ClaimInstance(AppPaths.DataRoot);
            if (_singleInstance == null)
            {
                MessageBox.Show("MyUserApp כבר פתוחה במחשב הזה.\nMyUserApp is already open on this computer (perhaps under another Windows account). " +
                                "Please use the open window, or close it first.", "MyUserApp", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            // M14: one data folder; on the first start the data of an earlier version is copied there (nothing is deleted)
            string problem = AppPaths.WritableProblem();
            if (problem != null)
                MessageBox.Show(problem, "MyUserApp data folder", MessageBoxButton.OK, MessageBoxImage.Warning);
            else if (AppPaths.MigrateLegacyData() is string migrated)
                MessageBox.Show(migrated, "MyUserApp data folder", MessageBoxButton.OK, MessageBoxImage.Information);
            // R3-L4: a clock that is behind the saved data
            if (ReportService.Instance.ClockWarning() is string clock)
                MessageBox.Show(clock, "Date and time", MessageBoxButton.OK, MessageBoxImage.Warning);
            // R3-M2: say early when the disk is nearly full (DICOM pictures are 30 MB each, exports double that)
            if (DiskSpace.LowSpaceWarning(AppPaths.DataRoot) is string low)
                MessageBox.Show(low, "Disk space", MessageBoxButton.OK, MessageBoxImage.Warning);
            // load the FOD models and warm up the GPU in the background, so the first Detect click is fast
            _ = FodDetectionService.Instance.WarmUpAsync();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _singleInstance?.ReleaseMutex(); } catch (Exception) { }
            base.OnExit(e);
        }
    }
}
