// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.AppContainer;
using System;
using System.Threading.Tasks;

[assembly: DoNotParallelize]

namespace Files.UITests
{
	public partial class App : Application
	{
		internal static Grid Root { get; private set; } = null!;

		public App() => InitializeComponent();

		protected override async void OnLaunched(LaunchActivatedEventArgs args)
		{
			Root = new Grid();
			var window = new Window { Title = "Files UI Tests", Content = Root };
			window.Activate();
			UITestMethodAttribute.DispatcherQueue = window.DispatcherQueue;

			try
			{
				Environment.ExitCode = await Task.Run(() =>
					MicrosoftTestingPlatformApplication.RunAsync(Environment.GetCommandLineArgs()[1..]));
			}
			finally
			{
				window.Close();
				Exit();
			}
		}
	}
}
