// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.Shared;

public static class NameSearchFlags
{
	/// <summary>The folder is hidden, or is in a hidden folder.</summary>
	public const byte Hidden = 1;

	/// <summary>The folder is synchronized with a cloud service, and can be slow to answer.</summary>
	public const byte Cloud = 2;
}
