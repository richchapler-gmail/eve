using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;

namespace maas
{
    /// <summary>Provides application-specific behavior to supplement the default Application class.</summary>
    public partial class App : Application
    {
        private Window? _window;

        /// <summary>Initializes the singleton application object.</summary>
        public App()
        {
            InitializeComponent();

            // A binding failure is otherwise only a count on a toolbar. Tracing names the property and the
            // type it was looked for on, which is the difference between "99+" and a thing that can be fixed.
            DebugSettings.IsBindingTracingEnabled = true;
            DebugSettings.BindingFailed += (_, failure) => System.Diagnostics.Debug.WriteLine($"BINDING FAILED: {failure.Message}");

            // Every way an exception can end the app is written down before it does; eve-interface/Diagnostics/CrashRecord.cs.
            UnhandledException += (_, unhandled) => maas.Diagnostics.CrashRecord.Write(unhandled.Exception, $"Application.UnhandledException ({unhandled.Message})");
            AppDomain.CurrentDomain.UnhandledException += (_, unhandled) => maas.Diagnostics.CrashRecord.Write(unhandled.ExceptionObject as Exception, "AppDomain.UnhandledException");
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, unobserved) => maas.Diagnostics.CrashRecord.Write(unobserved.Exception, "TaskScheduler.UnobservedTaskException");
        }

        /// <summary>Invoked when the application is launched.</summary>
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            _window = new MainWindow();
            _window.Activate();
        }
    }
}
