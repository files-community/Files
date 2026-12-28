// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Windows.Foundation;

namespace Files.App.Extensions
{
	public static class AsyncOperationExtensions
	{
		/// <summary>
		/// Waits for the operation, and cancels it when the token is canceled.
		/// </summary>
		/// <remarks>
		/// AsTask(token) only stops waiting for the operations created with AsyncInfo.Run, so the token they pass down is never canceled.
		/// </remarks>
		public static async Task<T> AsCancelableTask<T>(this IAsyncOperation<T> operation, CancellationToken cancellationToken)
		{
			var task = operation.AsTask();

			try
			{
				return await task.WaitAsync(cancellationToken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				SafetyExtensions.IgnoreExceptions(operation.Cancel);

				// Nobody waits for the operation anymore, so an error that comes later isn't reported as unhandled
				_ = task.ContinueWith(static t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);

				throw;
			}
		}
	}
}
