// File: MyUserApp/App.xaml.cs

using System.Windows;
using FellowOakDicom;
using FellowOakDicom.Imaging;

namespace MyUserApp
{
    public partial class App : Application
    {
        public App()
        {
            new DicomSetupBuilder()
          .RegisterServices(s => s.AddFellowOakDicom().AddImageManager<RawImageManager>())
          .Build();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // load the FOD models and warm up the GPU in the background, so the first Detect click is fast
            _ = Services.FodDetectionService.Instance.WarmUpAsync();
        }
    }
}