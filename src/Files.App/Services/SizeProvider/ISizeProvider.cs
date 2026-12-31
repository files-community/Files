// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Services.SizeProvider
{
	public interface ISizeProvider : IDisposable
	{
		event EventHandler<SizeChangedEventArgs> SizeChanged;

		Task CleanAsync();
		Task ClearAsync();

		/// <param name="isUserRequested">Sized before automatic requests and at normal priority, with subfolders of network folders sized at once.</param>
		Task UpdateAsync(string path, CancellationToken cancellationToken, bool isUserRequested = false);
		bool TryGetSize(string path, out ulong size);
	}
}
