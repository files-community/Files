// Copyright (c) 2024 Files Community
// Licensed under the MIT License. See the LICENSE.

using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.Security.Cryptography;

namespace Files.App.Helpers
{
	public static partial class Win32PInvoke
	{
		[StructLayout(LayoutKind.Sequential)]
		public unsafe struct SignDataHandle
		{
			public uint dwObjSize;
			public CMSG_SIGNER_INFO* pSignerInfo;
			public HCERTSTORE hCertStoreHandle;
		}

		[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
		public unsafe struct CRYPTUI_VIEWSIGNERINFO_STRUCT
		{
			public uint dwSize;
			public HWND hwndParent;
			public uint dwFlags;
			public PCSTR szTitle;
			public CMSG_SIGNER_INFO* pSignerInfo;
			public void* hMsg;
			public PCSTR pszOID;
			public uint? dwReserved;
			public uint cStores;
			public HCERTSTORE* rghStores;
			public uint cPropPages;
			public void* rgPropPages;
		}
	}
}
