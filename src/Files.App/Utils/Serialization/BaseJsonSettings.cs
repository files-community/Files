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

		/// <summary>
		/// Gets the saved values that aren't one of the options of their setting. The default is used for these without saving it.
		/// </summary>
		public static ConcurrentDictionary<string, (BaseJsonSettings Settings, long Value)> InvalidValues { get; } = [];

		public static void ResetInvalidValues()
		{
			foreach (var (name, (settings, _)) in InvalidValues)
				settings.JsonSettingsDatabase?.RemoveKey(name);

			InvalidValues.Clear();
		}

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
			if (value is not Enum enumValue || Enum.IsDefined(enumValue.GetType(), enumValue))
				return value;

			InvalidValues.TryAdd(propertyName, (this, Convert.ToInt64(enumValue)));
			return defaultValue;
		}

		protected TEnum GetEnum<TEnum>(TEnum defaultValue, [CallerMemberName] string propertyName = "") where TEnum : struct, Enum
		{
			// The value is saved as a number, which can be one that isn't a value of the enum
			var value = (TEnum)Enum.ToObject(typeof(TEnum), Get(Convert.ToInt64(defaultValue), propertyName));

			if (Enum.IsDefined(value))
				return value;

			InvalidValues.TryAdd(propertyName, (this, Convert.ToInt64(value)));
			return defaultValue;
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
