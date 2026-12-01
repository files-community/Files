// Copyright (c) Files Community
// Licensed under the MIT License.

using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;

namespace Files.App.Controls.DragDrop
{
	/// <summary>
	/// Resolves the drag-and-drop operation for folder drop targets across internal and external drags.
	/// </summary>
	public static class FileDragActions
	{
		public const string InternalDragProperty = "Files_InternalFileDrag";

		/// <summary>
		/// Chooses the accepted <see cref="DataPackageOperation"/> for a folder drop target.
		/// </summary>
		public static DataPackageOperation ChooseFolderOperation(
			DataPackageOperation requested, DataPackageOperation allowed, DragDropModifiers modifiers,
			bool isInternal, bool defaultToMove, bool copyFromArchive)
		{
			var operation = (modifiers & (DragDropModifiers.Alt | DragDropModifiers.Control | DragDropModifiers.Shift)) switch
			{
				DragDropModifiers.Control => DataPackageOperation.Copy,
				DragDropModifiers.Shift => DataPackageOperation.Move,
				DragDropModifiers.None => DataPackageOperation.None,
				_ => DataPackageOperation.Link,
			};

			if (operation == DataPackageOperation.None)
			{
				if (copyFromArchive)
					operation = DataPackageOperation.Copy;
				else if (isInternal)
					operation = defaultToMove ? DataPackageOperation.Move : DataPackageOperation.Copy;
				else if (requested is DataPackageOperation.Copy or DataPackageOperation.Move or DataPackageOperation.Link &&
					(allowed & requested) != DataPackageOperation.None)
					operation = requested;
				else if (allowed == DataPackageOperation.Move)
					operation = DataPackageOperation.Move;
				else
					// Without a single action from the source, prefer the non-destructive operation.
					operation = DataPackageOperation.Copy;
			}

			if (!isInternal)
				return operation & allowed;

			// Keep the copy flag for internal moves for hosts that negotiate the drag as a copy.
			return operation == DataPackageOperation.Move ? operation | DataPackageOperation.Copy : operation;
		}
	}
}
