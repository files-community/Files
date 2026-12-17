// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// The outcome of a move operation.
	/// </summary>
	/// <param name="History">The history of the moved items, or null when the move can't be undone.</param>
	/// <param name="AllItemsTransferred">Whether every requested item is at its destination.</param>
	/// <param name="FailureStatus">The status of the first item that failed to move, or null when none failed.</param>
	public readonly record struct MoveResult(IStorageHistory? History, bool AllItemsTransferred, FileSystemStatusCode? FailureStatus = null);
}
