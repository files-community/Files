// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Controls.DragDrop;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;

namespace Files.Platform.Tests.DragDrop
{
	[TestClass]
	public sealed class FileDragActionsTests
	{
		private const DataPackageOperation CopyOrMove = DataPackageOperation.Copy | DataPackageOperation.Move;

		[TestMethod]
		[DataRow(DataPackageOperation.Copy, CopyOrMove, true, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.Move, CopyOrMove, false, DataPackageOperation.Move)]
		[DataRow(DataPackageOperation.None, DataPackageOperation.Copy, true, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.None, DataPackageOperation.Move, false, DataPackageOperation.Move)]
		[DataRow(DataPackageOperation.None, CopyOrMove, true, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.None, CopyOrMove | DataPackageOperation.Link, true, DataPackageOperation.Copy)]
		[DataRow(CopyOrMove, CopyOrMove, true, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.Move, DataPackageOperation.Copy, true, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.None, DataPackageOperation.None, true, DataPackageOperation.None)]
		public void ExternalDrag_UsesSourceAction(DataPackageOperation requested, DataPackageOperation allowed,
			bool sameDrive, DataPackageOperation expected)
		{
			Assert.AreEqual(expected, FileDragActions.ChooseFolderOperation(requested, allowed, DragDropModifiers.None,
				isInternal: false, defaultToMove: sameDrive, copyFromArchive: false));
		}

		[TestMethod]
		[DataRow(DataPackageOperation.Move, CopyOrMove, DragDropModifiers.Control, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.Copy, CopyOrMove, DragDropModifiers.Shift, DataPackageOperation.Move)]
		[DataRow(DataPackageOperation.Copy, DataPackageOperation.Copy, DragDropModifiers.Shift, DataPackageOperation.None)]
		[DataRow(DataPackageOperation.Move, DataPackageOperation.Move, DragDropModifiers.Control, DataPackageOperation.None)]
		public void ExternalDrag_ModifiersRequireAnOfferedAction(DataPackageOperation requested, DataPackageOperation allowed,
			DragDropModifiers modifiers, DataPackageOperation expected)
		{
			Assert.AreEqual(expected, FileDragActions.ChooseFolderOperation(requested, allowed, modifiers,
				isInternal: false, defaultToMove: true, copyFromArchive: false));
		}

		[TestMethod]
		[DataRow(true, false, DragDropModifiers.None, CopyOrMove)]
		[DataRow(false, false, DragDropModifiers.None, DataPackageOperation.Copy)]
		[DataRow(true, true, DragDropModifiers.None, DataPackageOperation.Copy)]
		[DataRow(true, false, DragDropModifiers.Control, DataPackageOperation.Copy)]
		[DataRow(false, false, DragDropModifiers.Shift, CopyOrMove)]
		[DataRow(true, false, DragDropModifiers.Control | DragDropModifiers.Shift, DataPackageOperation.Link)]
		[DataRow(true, false, DragDropModifiers.Alt, DataPackageOperation.Link)]
		public void InternalDrag_PreservesDefaultsAndModifierOverrides(bool sameDrive, bool archive,
			DragDropModifiers modifiers, DataPackageOperation expected)
		{
			Assert.AreEqual(expected, FileDragActions.ChooseFolderOperation(DataPackageOperation.None, CopyOrMove, modifiers,
				isInternal: true, defaultToMove: sameDrive, copyFromArchive: archive));
		}
	}
}
