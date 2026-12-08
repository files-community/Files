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
			var handled = exception is SevenZipOpenFailedException szofex && szofex.Result is OperationResult.WrongPassword ||
				exception is ExtractionFailedException efex && efex.Result is OperationResult.WrongPassword ||
				exception is FtpAuthenticationException ||
				exception is ICSharpCode.SharpZipLib.Zip.ZipException szlzex && szlzex.Message.Contains("password");

			if (!handled || PasswordRequestedCallback is null)
				throw exception;

			// The items that share the credentials get the entered password too
			var credentials = await PasswordRequestedCallback(this);
			Credentials ??= credentials;
			(Credentials.UserName, Credentials.Password) = (credentials.UserName, credentials.Password);

			return await func();
		}

		async Task RetryWithCredentialsAsync(Func<Task> func, Exception exception)
		{
			var handled = exception is SevenZipOpenFailedException szofex && szofex.Result is OperationResult.WrongPassword ||
				exception is ExtractionFailedException efex && efex.Result is OperationResult.WrongPassword ||
				exception is FtpAuthenticationException ||
				exception is ICSharpCode.SharpZipLib.Zip.ZipException szlzex && szlzex.Message.Contains("password");

			if (!handled || PasswordRequestedCallback is null)
				throw exception;

			// The items that share the credentials get the entered password too
			var credentials = await PasswordRequestedCallback(this);
			Credentials ??= credentials;
			(Credentials.UserName, Credentials.Password) = (credentials.UserName, credentials.Password);

			await func();
		}

		void CopyFrom(IPasswordProtectedItem parent)
		{
			Credentials = parent.Credentials;
			PasswordRequestedCallback = parent.PasswordRequestedCallback;
		}
	}
}
