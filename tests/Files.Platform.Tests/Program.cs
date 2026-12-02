// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Linux.Previews;
using Files.Platform.Tests.SystemIntegration;
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Files.Platform.Tests
{
	internal static class Program
	{
		public static async Task<int> Main(string[] args)
		{
			if (HtmlSnapshotHelper.TryRunHelper(args, out var exitCode)) return exitCode;

			// Microsoft.Testing.Platform opens its control named pipe under TESTINGPLATFORM_PIPE_DIRECTORY (or TMPDIR),
			// which fails before any test starts when TMPDIR exceeds the 103-byte socket limit.
			using var pipeDir = OperatingSystem.IsLinux()
				&& string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TESTINGPLATFORM_PIPE_DIRECTORY"))
				&& Encoding.UTF8.GetByteCount(Path.GetTempPath()) > 60
				? ShortTempDirectory.Create("mtp-")
				: null;
			if (pipeDir is not null)
				Environment.SetEnvironmentVariable("TESTINGPLATFORM_PIPE_DIRECTORY", pipeDir.Path);

			return await MicrosoftTestingPlatformApplication.RunAsync(args);
		}
	}
}
