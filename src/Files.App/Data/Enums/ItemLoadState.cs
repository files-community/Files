// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

namespace Files.App.Data.Enums
{
	/// <summary>
	/// Defines constants that specify how far the item load of a folder or search has gone.
	/// </summary>
	public enum ItemLoadState
	{
		/// <summary>
		/// No load has completed for the current folder or search.
		/// </summary>
		None,

		/// <summary>
		/// The items are being enumerated.
		/// </summary>
		Enumerating,

		/// <summary>
		/// The latest load has completed, whether or not it found items.
		/// </summary>
		Completed,
	}
}
