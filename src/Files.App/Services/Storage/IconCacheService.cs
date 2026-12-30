// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Files.App.Services
{
	internal sealed class IconCacheService : IIconCacheService
	{
		private readonly ConcurrentDictionary<string, byte[]?> _cache = new();
		private readonly ConcurrentDictionary<string, BitmapImage> _imageCache = new();
		private readonly ConcurrentDictionary<string, Task<byte[]?>> _pending = new();

		// Folders with many new types must not flood the server with requests
		private readonly SemaphoreSlim _serverRequests = new(6);

		public Task<byte[]?> GetIconAsync(string? itemPath, string? extension, bool isFolder, uint size)
		{
			var key = $"{(isFolder ? ":folder:" : (extension?.ToLowerInvariant() ?? ":noext:"))}:{size}:{App.AppModel.AppWindowDPI}";

			if (_cache.TryGetValue(key, out var cached))
				return Task.FromResult(cached);

			// Callers that ask for the same type while it is being fetched share one server call
			if (_pending.TryGetValue(key, out var inFlight))
				return inFlight;

			var fetch = FetchIconAsync(key, extension, isFolder, size);
			var winner = _pending.GetOrAdd(key, fetch);
			if (winner == fetch)
				_ = fetch.ContinueWith(task => _pending.TryRemove(new(key, task)), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

			return winner;
		}

		private async Task<byte[]?> FetchIconAsync(string key, string? extension, bool isFolder, uint size)
		{
			var scaledSize = size * App.AppModel.AppWindowDPI;
			var pixels = new[] { 16, 24, 32, 48, 64, 96, 128, 256 }.FirstOrDefault(value => value >= scaledSize, 256);
			byte[]? icon;
			await _serverRequests.WaitAsync();
			try
			{
				var buffer = await Server.IconService.GetGenericIconAsync(extension ?? string.Empty, isFolder, pixels);
				icon = buffer.Length == 0 ? null : buffer.ToArray();
			}
			catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or ArgumentNullException)
			{
				App.Logger.LogInformation(ex, "Could not load a generic icon from the server.");
				return null;
			}
			finally
			{
				_serverRequests.Release();
			}

			_cache.TryAdd(key, icon);
			return icon;
		}

		public async Task<BitmapImage?> GetIconImageAsync(string? itemPath, string? extension, bool isFolder, uint size)
		{
			// BitmapImage has thread affinity, so only the main window's dispatcher may use this cache
			if (DispatcherQueue.GetForCurrentThread() is null)
				return null;

			var key = $"{(isFolder ? ":folder:" : (extension?.ToLowerInvariant() ?? ":noext:"))}:{size}:{App.AppModel.AppWindowDPI}";
			if (_imageCache.TryGetValue(key, out var cached))
				return cached;

			var data = await GetIconAsync(itemPath, extension, isFolder, size);
			if (data is null)
				return null;

			var image = await data.ToBitmapAsync();
			if (image is not null)
				_imageCache.TryAdd(key, image);

			return image;
		}

		public void Clear()
		{
			_cache.Clear();
			_imageCache.Clear();
			_pending.Clear();
		}
	}
}
