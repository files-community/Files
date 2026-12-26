// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Data.EventArguments
{
	public sealed class LayoutModeEventArgs
	{
		public readonly FolderLayoutModes LayoutMode;

		// Chosen from all the items of the folder, so it must not be predicted again
		public readonly bool IsAdaptiveResult;

		internal LayoutModeEventArgs(FolderLayoutModes layoutMode, bool isAdaptiveResult = false)
		{
			LayoutMode = layoutMode;
			IsAdaptiveResult = isAdaptiveResult;
		}
	}
}
