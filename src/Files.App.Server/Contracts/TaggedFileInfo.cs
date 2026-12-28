// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Server;

// A struct, so the entire list crosses the ABI in one array.
public struct TaggedFileInfo
{
	public string Path;
	// The tags are separated by commas
	public string Tags;
	// Zero when the file has no id
	public ulong FileId;
}
