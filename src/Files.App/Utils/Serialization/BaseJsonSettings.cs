// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Diagnostics.CodeAnalysis;

namespace Files.App.Utils.Serialization
{
	/// <summary>
	/// A base class to easily manage all application's settings.
	/// </summary>
	internal abstract class BaseJsonSettings : ISettingsSharingContext
	{
		private ISettingsSharingContext? _settingsSharingContext;

		public bool IsAvailable { get; protected set; }

		private IJsonSettingsSerializer? _JsonSettingsSerializer;
		protected IJsonSettingsSerializer? JsonSettingsSerializer
		{
			get => _settingsSharingContext?.Instance?.JsonSettingsSerializer ?? _JsonSettingsSerializer;
			set => _JsonSettingsSerializer = value;
		}

		private IJsonSettingsDatabase? _JsonSettingsDatabase;
		protected IJsonSettingsDatabase? JsonSettingsDatabase
		{
			get => _settingsSharingContext?.Instance?.JsonSettingsDatabase ?? _JsonSettingsDatabase;
			set => _JsonSettingsDatabase = value;
		}

		BaseJsonSettings ISettingsSharingContext.Instance => this;

		// The enum settings that were read, each with a check of its saved value
		private static readonly ConcurrentDictionary<string, Func<bool>> enumSettings = [];

		/// <summary>
		/// Gets the settings whose saved value isn't one of their options. The default is used for these without saving it.
		/// </summary>
		public static ConcurrentDictionary<string, Func<bool>> InvalidValues { get; } = [];

		// Raised on the thread that read the setting
		public static event Action? InvalidValueFound;

		public event EventHandler<SettingChangedEventArgs>? OnSettingChangedEvent;

		public virtual bool FlushSettings()
		{
			return JsonSettingsDatabase?.FlushSettings() ?? false;
		}

		public virtual object ExportSettings()
		{
			return JsonSettingsDatabase is null ? false : JsonSettingsDatabase.ExportSettings();
		}

		public virtual bool ImportSettings(object import)
		{
			return JsonSettingsDatabase?.ImportSettings(import) ?? false;
		}

		public bool RegisterSettingsContext(ISettingsSharingContext settingsSharingContext)
		{
			if (_settingsSharingContext is null)
			{
				// Can register only once
				_settingsSharingContext = settingsSharingContext;
				IsAvailable = settingsSharingContext.Instance.IsAvailable;
				settingsSharingContext.Instance.OnSettingChangedEvent += (_, e) =>
				{
					if (e.NewValue is JsonElement)
						OnSharedSettingChanged(e.SettingName);
				};
				return true;
			}

			return false;
		}

		public ISettingsSharingContext GetSharingContext()
		{
			return _settingsSharingContext ?? this;
		}


		[return: NotNullIfNotNull(nameof(defaultValue))]
		protected virtual TValue? Get<TValue>(TValue? defaultValue, [CallerMemberName] string propertyName = "")
		{
			if (string.IsNullOrEmpty(propertyName))
			{
				return defaultValue;
			}

			var value = JsonSettingsDatabase is null ? defaultValue : JsonSettingsDatabase.GetValue(propertyName, defaultValue) ?? defaultValue;

			// A saved number that isn't one of the values of the enum is replaced with the default
			return value is Enum enumValue && IsInvalidEnum(enumValue, defaultValue, propertyName) ? defaultValue : value;
		}

		// Enum settings that are saved as a number must be read with this, so a number that isn't a value of the enum is found
		protected TEnum GetEnum<TEnum>(TEnum defaultValue, [CallerMemberName] string propertyName = "") where TEnum : struct, Enum
		{
			var isDefined = TryRead(out var value);
			return IsInvalidValue(propertyName, !isDefined, () => !TryRead(out _)) ? defaultValue : value;

			// A number that doesn't fit the type of the enum isn't one of its values
			bool TryRead(out TEnum result)
			{
				var number = Get(Convert.ToInt64(defaultValue), propertyName);
				result = (TEnum)Enum.ToObject(typeof(TEnum), number);
				return Enum.IsDefined(result) && Convert.ToInt64(result) == number;
			}
		}

		private bool IsInvalidEnum<TValue>(Enum value, TValue? defaultValue, string name)
			=> IsInvalidValue(name, !Enum.IsDefined(value.GetType(), value), () => JsonSettingsDatabase is { } database && database.GetValue(name, defaultValue) is Enum saved && !Enum.IsDefined(saved.GetType(), saved));

		private static bool IsInvalidValue(string name, bool isInvalid, Func<bool> check)
		{
			enumSettings.TryAdd(name, check);
			if (isInvalid && InvalidValues.TryAdd(name, check))
				InvalidValueFound?.Invoke();
			return isInvalid;
		}

		// Checks the enum settings that were read again, after they changed outside the app
		public static void UpdateInvalidValues()
		{
			foreach (var (name, isInvalid) in enumSettings)
			{
				if (!isInvalid())
					InvalidValues.TryRemove(name, out _);
				else if (InvalidValues.TryAdd(name, isInvalid))
					InvalidValueFound?.Invoke();
			}
		}

		protected virtual bool Set<TValue>(TValue? value, [CallerMemberName] string propertyName = "")
		{
			if (string.IsNullOrEmpty(propertyName))
			{
				return false;
			}

			if (JsonSettingsDatabase is not null &&
				(!JsonSettingsDatabase.GetValue<TValue>(propertyName)?.Equals(value) ?? true) &&
				JsonSettingsDatabase.SetValue(propertyName, value))
			{
				RaiseOnSettingChangedEvent(this, new SettingChangedEventArgs(propertyName, value));
				return true;
			}

			return false;
		}

		protected virtual void OnSharedSettingChanged(string name) { }

		protected virtual void RaiseOnSettingChangedEvent(object sender, SettingChangedEventArgs e)
		{
			OnSettingChangedEvent?.Invoke(sender, e);
			_settingsSharingContext?.Instance.RaiseOnSettingChangedEvent(sender, e);
		}
	}
}
