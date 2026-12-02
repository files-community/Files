// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Diagnostics;
using System.IO;

namespace Files.Platform.Tests.SystemIntegration
{
	/// <summary>
	/// A throwaway <c>dbus-daemon</c> with no service activation, so tests never touch (or launch anything on) the user's real session bus.
	/// </summary>
	internal sealed class PrivateBus : IDisposable
	{
		private readonly Process process;
		private readonly ShortTempDirectory directory;

		public string Address { get; }

		private PrivateBus(Process process, ShortTempDirectory directory, string address)
		{
			this.process = process;
			this.directory = directory;
			Address = address;
		}

		public static PrivateBus Start()
		{
			// The bus listens on a Unix socket inside this directory: keep the path short whatever $TMPDIR is.
			var directory = ShortTempDirectory.Create("fbus-");
			Process? process = null;
			try
			{
				var config = Path.Combine(directory.Path, "bus.conf");
				File.WriteAllText(config, $"""
					<!DOCTYPE busconfig PUBLIC "-//freedesktop//DTD D-Bus Bus Configuration 1.0//EN" "http://www.freedesktop.org/standards/dbus/1.0/busconfig.dtd">
					<busconfig>
					  <type>session</type>
					  <listen>unix:path={directory.Path}/bus</listen>
					  <auth>EXTERNAL</auth>
					  <policy context="default">
					    <allow send_destination="*" eavesdrop="true"/>
					    <allow eavesdrop="true"/>
					    <allow own="*"/>
					  </policy>
					</busconfig>
					""");

				var startInfo = new ProcessStartInfo("dbus-daemon")
				{
					UseShellExecute = false,
					RedirectStandardOutput = true,
					RedirectStandardError = false,
				};
				startInfo.ArgumentList.Add("--nofork");
				startInfo.ArgumentList.Add("--nosyslog");
				startInfo.ArgumentList.Add("--print-address");
				startInfo.ArgumentList.Add("--config-file=" + config);

				try
				{
					process = Process.Start(startInfo);
				}
				catch (System.ComponentModel.Win32Exception)
				{
					Assert.Inconclusive("dbus-daemon is not installed.");
					throw;
				}

				var address = process!.StandardOutput.ReadLine();
				if (string.IsNullOrEmpty(address))
					Assert.Inconclusive("dbus-daemon did not start.");

				var bus = new PrivateBus(process, directory, address!.Trim());
				directory = null;
				process = null;
				return bus;
			}
			finally
			{
				if (process is not null)
				{
					try { process.Kill(); } catch (InvalidOperationException) { }
					process.WaitForExit(2000);
					process.Dispose();
				}

				directory?.Dispose();
			}
		}

		public void Dispose()
		{
			try { process.Kill(); } catch (InvalidOperationException) { }
			process.WaitForExit(2000);
			process.Dispose();
			directory.Dispose();
		}
	}
}
