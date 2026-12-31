// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Diagnostics.CodeAnalysis;

namespace Files.Shared;

public static class ServerChangeNames
{
	public const string PinnedFolders = "PinnedFolders";
	public const string RecentItems = "RecentItems";
	public const string Libraries = "Libraries";
	public const string Network = "Network";
	public const string RecycleBin = "RecycleBin";
	public const string Drives = "Drives";
	public const string Updates = "Updates";

	public static string Settings(string fileName) => $"Settings:{fileName}";

	private const string FolderUpdatedPrefix = "FolderUpdated:";

	public static string FolderUpdated(string path) => $"{FolderUpdatedPrefix}{path}";

	public static bool TryGetFolderUpdatedPath(string name, [NotNullWhen(true)] out string? path)
	{
		path = name.StartsWith(FolderUpdatedPrefix, StringComparison.Ordinal) ? name[FolderUpdatedPrefix.Length..] : null;
		return path is not null;
	}
}
