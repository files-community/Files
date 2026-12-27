// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

namespace Files.App.Data.Contracts
{
	public interface IApplicationSettingsService : IBaseSettingsService
	{
		/// <summary>
		/// Gets or sets a value indicating whether or not the user clicked the 'review' prompt.
		/// </summary>
		bool HasClickedReviewPrompt { get; set; }

		/// <summary>
		/// Gets or sets a value indicating whether or not the user clicked the 'sponsor' prompt.
		/// </summary>
		bool HasClickedSponsorPrompt { get; set; }

		/// <summary>
		/// Gets or sets a value indicating whether or not to display a prompt when running the app as administrator.
		/// </summary>
		bool ShowRunningAsAdminPrompt { get; set; }

		/// <summary>
		/// Gets or sets a value indicating whether or not to display a prompt when creating an alternate data stream.
		/// </summary>
		bool ShowDataStreamsAreHiddenPrompt { get; set; }

	}
}
