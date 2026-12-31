// Copyright (c) 2024 Files Community
// Licensed under the MIT License. See the LICENSE.

namespace Files.App.Helpers
{
	public static partial class Win32PInvoke
	{
		public static readonly Guid DataTransferManagerInteropIID =
			new(0xa5caee9b, 0x8708, 0x49d1, 0x8d, 0x36, 0x67, 0xd2, 0x5a, 0x8d, 0xa0, 0x0c);

		public const int FILE_NOTIFY_CHANGE_STREAM_NAME = 512;
		public const int FILE_NOTIFY_CHANGE_STREAM_SIZE = 1024;
		public const int FILE_NOTIFY_CHANGE_STREAM_WRITE = 2048;

		public const int INVALID_HANDLE_VALUE = -1;
		public const int FILE_SHARE_READ = 0x00000001;
		public const int FILE_SHARE_WRITE = 0x00000002;
		public const int OPEN_EXISTING = 3;
		public const int IOCTL_STORAGE_EJECT_MEDIA = 0x2D4808;
		public const int IOCTL_STORAGE_MEDIA_REMOVAL = 0x002D4804;

		public const int MNC_CLOSE = 1;

		public const uint CREATE_NEW = 1;
	}
}
