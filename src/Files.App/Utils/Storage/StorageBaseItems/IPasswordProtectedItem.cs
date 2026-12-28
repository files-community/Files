// Copyright (c) Files Community
// Licensed under the MIT License.

using FluentFTP.Exceptions;
using SevenZip;

namespace Files.App.Utils.Storage
{
	public interface IPasswordProtectedItem
	{
		StorageCredential? Credentials { get; set; }

		Func<IPasswordProtectedItem, Task<StorageCredential>>? PasswordRequestedCallback { get; set; }

		async Task<TOut> RetryWithCredentialsAsync<TOut>(Func<Task<TOut>> func, Exception exception)
		{
			if (!IsWrongPassword(exception) || PasswordRequestedCallback is null)
				throw exception;

			// The same credentials failing twice mean the item is damaged, so they aren't requested again
			var failed = Credentials?.HasPassword is true ? (Credentials.UserName, Credentials.Password) : default((string, string)?);

			// The password is requested again until it is right or the request is canceled
			while (true)
			{
				// The items that share the credentials get the entered password too
				var credentials = await PasswordRequestedCallback(this);
				if (failed == (credentials.UserName, credentials.Password))
					throw exception;

				Credentials ??= credentials;
				(Credentials.UserName, Credentials.Password) = (credentials.UserName, credentials.Password);

				try
				{
					return await func();
				}
				catch (Exception ex) when (IsWrongPassword(ex))
				{
					exception = ex;
					failed = (credentials.UserName, credentials.Password);
				}
			}
		}

		Task RetryWithCredentialsAsync(Func<Task> func, Exception exception)
			=> RetryWithCredentialsAsync(async () => { await func(); return true; }, exception);

		private static bool IsWrongPassword(Exception exception)
			=> exception is SevenZipOpenFailedException szofex && szofex.Result is OperationResult.WrongPassword ||
				exception is ExtractionFailedException efex && efex.Result is OperationResult.WrongPassword ||
				exception is FtpAuthenticationException ||
				exception is ICSharpCode.SharpZipLib.Zip.ZipException szlzex && szlzex.Message.Contains("password");

		void CopyFrom(IPasswordProtectedItem parent)
		{
			Credentials = parent.Credentials;
			PasswordRequestedCallback = parent.PasswordRequestedCallback;
		}
	}
}
