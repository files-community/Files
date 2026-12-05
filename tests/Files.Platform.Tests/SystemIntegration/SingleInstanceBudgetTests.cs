// Copyright (c) Files Community
// Licensed under the MIT License.

#pragma warning disable CA1416

using Files.Platform.Abstractions.Instance;
using Files.Platform.Linux.Instance;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace Files.Platform.Tests.SystemIntegration
{
	/// <summary>
	/// The D-Bus connect and the election after it share one budget.
	/// </summary>
	[TestClass]
	public sealed class SingleInstanceBudgetTests
	{
		private static readonly InstanceRequest Launch = new(InstanceRequestKind.CommandLine, "/", []);

		[TestMethod]
		public async Task ConnectGetsTheBusTimeoutWhenTheBudgetIsLarge()
		{
			var seen = TimeSpan.Zero;
			var runtime = ShortTempDirectory.Create("bg-").Path;
			try
			{
				var options = new SingleInstanceOptions
				{
					RuntimeDirectory = runtime,
					BusConnector = (_, timeout) => { seen = timeout; return Task.FromResult<DBusConnection?>(null); },
				};
				await using var service = new LinuxSingleInstanceService(options);
				Assert.IsTrue(await service.TryBecomePrimaryAsync(Launch));
				Assert.AreEqual(TimeSpan.FromSeconds(3), seen);
			}
			finally
			{
				Directory.Delete(runtime, true);
			}
		}

		[TestMethod]
		public async Task ConnectGetsNoMoreThanTheBudget()
		{
			var seen = TimeSpan.Zero;
			var runtime = ShortTempDirectory.Create("bg-").Path;
			try
			{
				var options = new SingleInstanceOptions
				{
					RuntimeDirectory = runtime,
					ElectionBudget = TimeSpan.FromSeconds(1),
					BusConnector = (_, timeout) => { seen = timeout; return Task.FromResult<DBusConnection?>(null); },
				};
				await using var service = new LinuxSingleInstanceService(options);
				Assert.IsTrue(await service.TryBecomePrimaryAsync(Launch));
				Assert.IsTrue(seen > TimeSpan.Zero && seen <= TimeSpan.FromSeconds(1), $"connect timeout was {seen}");
			}
			finally
			{
				Directory.Delete(runtime, true);
			}
		}

		[TestMethod]
		public async Task SlowConnectLeavesTheElectionOnlyTheRemainingTime()
		{
			var runtime = ShortTempDirectory.Create("bg-").Path;
			try
			{
				var budget = TimeSpan.FromMilliseconds(400);
				await using var first = new LinuxSingleInstanceService(new SingleInstanceOptions { DisableDBus = true, RuntimeDirectory = runtime });
				Assert.IsTrue(await first.TryBecomePrimaryAsync(Launch));

				// A connect that fails only after the whole budget is gone: the election must not start a fresh budget,
				// so the launch runs on its own instead of forwarding to the live primary.
				var slow = new SingleInstanceOptions
				{
					RuntimeDirectory = runtime,
					ElectionBudget = budget,
					BusConnector = async (_, _) => { await Task.Delay(budget + TimeSpan.FromMilliseconds(100)); return null; },
				};
				await using var exhausted = new LinuxSingleInstanceService(slow);
				var started = DateTime.UtcNow;
				Assert.IsTrue(await exhausted.TryBecomePrimaryAsync(Launch), "no time left: falls back to running uncoordinated");
				Assert.IsTrue(DateTime.UtcNow - started < budget + TimeSpan.FromSeconds(2));

				// The same connector with a budget that is not used up still forwards.
				var fast = slow with { ElectionBudget = TimeSpan.FromSeconds(5), BusConnector = (_, _) => Task.FromResult<DBusConnection?>(null) };
				await using var forwarded = new LinuxSingleInstanceService(fast);
				Assert.IsFalse(await forwarded.TryBecomePrimaryAsync(Launch));
			}
			finally
			{
				Directory.Delete(runtime, true);
			}
		}
	}
}
