// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Server;

public sealed partial class FileTagsService
{
	private FileTagsService() { }

	public static TaggedFileInfo[] GetTaggedFiles() => TagCatalog.Items.GetAsync().GetAwaiter().GetResult();
}
