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
			bool isInternal, bool defaultToMove, bool copyFromArchive, bool supportsLink = true)
		{
			var supportedOperations = DataPackageOperation.Copy | DataPackageOperation.Move |
				(supportsLink ? DataPackageOperation.Link : DataPackageOperation.None);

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
				{
					operation = DataPackageOperation.Copy;
				}
				else if (isInternal)
				{
					operation = defaultToMove ? DataPackageOperation.Move : DataPackageOperation.Copy;
				}
				else
				{
					var effectiveAllowed = allowed & supportedOperations;
					if (requested is DataPackageOperation.Copy or DataPackageOperation.Move or DataPackageOperation.Link &&
						(effectiveAllowed & requested) != DataPackageOperation.None)
					{
						operation = requested;
					}
					else if (effectiveAllowed is DataPackageOperation.Copy or DataPackageOperation.Move or DataPackageOperation.Link)
					{
						operation = effectiveAllowed;
					}
					else
					{
						// When the host leaves RequestedOperation unset and multiple actions are allowed
						// (such as an XDND source that sends no requested action), preserve the pre-PR same-drive move / cross-drive copy default.
						var defaultOperation = defaultToMove ? DataPackageOperation.Move : DataPackageOperation.Copy;
						if ((effectiveAllowed & defaultOperation) != DataPackageOperation.None)
							operation = defaultOperation;
						else if ((effectiveAllowed & DataPackageOperation.Copy) != DataPackageOperation.None)
							operation = DataPackageOperation.Copy;
						else if ((effectiveAllowed & DataPackageOperation.Move) != DataPackageOperation.None)
							operation = DataPackageOperation.Move;
						else if ((effectiveAllowed & DataPackageOperation.Link) != DataPackageOperation.None)
							operation = DataPackageOperation.Link;
					}
				}
			}

			if (!isInternal)
				return operation & allowed & supportedOperations;

			if ((operation & supportedOperations) == DataPackageOperation.None)
				return DataPackageOperation.None;

			// Keep the copy flag for internal moves for hosts that negotiate the drag as a copy.
			return operation == DataPackageOperation.Move ? operation | DataPackageOperation.Copy : operation;
		}
	}
}
