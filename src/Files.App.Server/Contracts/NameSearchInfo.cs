// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Server;

/// <summary>
/// The items, or the folders that contain them, found in a name index.
/// </summary>
public sealed partial class NameSearchInfo
{
	public string[] Paths { get; }

	/// <summary>
	/// The <see cref="NameSearchFlags"/> of each path.
	/// </summary>
	public byte[] Flags { get; }

	internal NameSearchInfo(string[] paths, byte[] flags)
	{
		Paths = paths;
		Flags = flags;
	}
}
