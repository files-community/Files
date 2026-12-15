// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Text;

namespace Files.Shared.Helpers
{
	public static class PowerShellHelpers
	{
		/// <summary>
		/// Returns the value as a single quoted PowerShell string.
		/// </summary>
		public static string ToStringLiteral(string? value)
		{
			// PowerShell also ends a string at the curly single quotes, so each one is doubled like the straight one
			var literal = new StringBuilder("'");
			foreach (var c in value ?? string.Empty)
			{
				if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
					literal.Append(c);

				literal.Append(c);
			}

			return literal.Append('\'').ToString();
		}
	}
}
