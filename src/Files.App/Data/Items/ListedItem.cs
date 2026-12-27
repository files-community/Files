// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.ViewModels.Properties;
using Files.Shared.Helpers;
using FluentFTP;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using Windows.Storage;
using Windows.Win32.UI.WindowsAndMessaging;
using ByteSize = ByteSizeLib.ByteSize;

#pragma warning disable CS0618 // Type or member is obsolete

namespace Files.App.Utils
{
	public partial class ListedItem : ObservableObject, IGroupableItem, IListedItem
	{
		protected static IUserSettingsService UserSettingsService { get; } = Ioc.Default.GetRequiredService<IUserSettingsService>();

		protected static IStartMenuService StartMenuService { get; } = Ioc.Default.GetRequiredService<IStartMenuService>();

		protected static readonly IFileTagsSettingsService fileTagsSettingsService = Ioc.Default.GetRequiredService<IFileTagsSettingsService>();

		protected static readonly IDateTimeFormatter dateTimeFormatter = Ioc.Default.GetRequiredService<IDateTimeFormatter>();

		public bool IsHiddenItem { get; set; } = false;

		public StorageItemTypes PrimaryItemAttribute { get; set; }

		public byte[]? PreloadedIconData { get; set; }

		public bool NeedsDelayedThumbnailLoad { get; set; }

		private IReadOnlyDictionary<string, ShellPropertyValue>? _ShellPropertyValues;
		public IReadOnlyDictionary<string, ShellPropertyValue>? ShellPropertyValues
		{
			get => _ShellPropertyValues;
			set => SetProperty(ref _ShellPropertyValues, value);
		}

		private volatile int itemPropertiesInitialized = 0;
		public bool ItemPropertiesInitialized
		{
			get => itemPropertiesInitialized == 1;
			set => Interlocked.Exchange(ref itemPropertiesInitialized, value ? 1 : 0);
		}

		public string ItemTooltipText
		{
			get
			{
				var tooltipBuilder = new StringBuilder();
				tooltipBuilder.AppendLine($"{Strings.NameWithColon.GetLocalizedResource()} {Name}");
				tooltipBuilder.AppendLine($"{Strings.ItemType.GetLocalizedResource()} {itemType}");
				tooltipBuilder.Append($"{Strings.ToolTipDescriptionDate.GetLocalizedResource()} {ItemDateModified}");
				if (!string.IsNullOrWhiteSpace(FileSize))
					tooltipBuilder.Append($"{Environment.NewLine}{Strings.SizeLabel.GetLocalizedResource()} {FileSize}");
				if (!string.IsNullOrWhiteSpace(ImageDimensions))
					tooltipBuilder.Append($"{Environment.NewLine}{Strings.PropertyDimensionsColon.GetLocalizedResource()} {ImageDimensions}");
				if (!string.IsNullOrWhiteSpace(MediaDuration))
					tooltipBuilder.Append($"{Environment.NewLine}{Strings.PropertyDuration.GetLocalizedResource()}: {MediaDuration}");
				if (SyncStatusUI.LoadSyncStatus)
					tooltipBuilder.Append($"{Environment.NewLine}{Strings.StatusWithColon.GetLocalizedResource()} {syncStatusUI.SyncStatusString}");

				return tooltipBuilder.ToString();
			}
		}

		public string? FolderRelativeId { get; set; }

		public bool ContainsFilesOrFolders { get; set; } = true;

		private bool loadFileIcon;
		public bool LoadFileIcon
		{
			get => loadFileIcon;
			set => SetProperty(ref loadFileIcon, value);
		}

		private bool loadCustomIcon;
		public bool LoadCustomIcon
		{
			get => loadCustomIcon;
			set => SetProperty(ref loadCustomIcon, value);
		}

		// Note: Never attempt to call this from a secondary window or another thread, create a new instance from CustomIconSource instead
		// TODO: eventually we should remove this b/c it's not thread safe
		private BitmapImage? customIcon;
		public BitmapImage? CustomIcon
		{
			get => customIcon;
			set
			{
				LoadCustomIcon = true;
				SetProperty(ref customIcon, value);
			}
		}

		public ulong? FileFRN { get; set; }

		private string[]? fileTags;
		[DisallowNull]
		public string[]? FileTags
		{
			get => fileTags;
			set
			{
				if (fileTags is not null && fileTags.SequenceEqual(value))
					return;

				// fileTags is null when the item is first created
				var fileTagsInitialized = fileTags is not null;
				if (SetProperty(ref fileTags, value))
				{
					// only set the tags if the file tags have been changed
					if (fileTagsInitialized)
					{
						var path = this.GetRequiredPath();
						var dbInstance = FileTagsHelper.GetDbInstance();
						dbInstance.SetTags(path, FileFRN, value);
						_ = FileTagsHelper.WriteFileTagAsync(path, value);
					}

					HasTags = !value.IsEmpty();
					OnPropertyChanged(nameof(FileTagsUI));
				}
			}
		}

		public IList<TagViewModel>? FileTagsUI
		{
			get => fileTagsSettingsService.GetTagsByIds(FileTags);
		}

		private Uri? customIconSource;
		public Uri? CustomIconSource
		{
			get => customIconSource;
			set => SetProperty(ref customIconSource, value);
		}

		private double opacity;
		public double Opacity
		{
			get => opacity;
			set => SetProperty(ref opacity, value);
		}

		private bool hasTags;
		public bool HasTags
		{
			get => hasTags;
			set => SetProperty(ref hasTags, value);
		}

		private CloudDriveSyncStatusUI syncStatusUI = new();
		public CloudDriveSyncStatusUI SyncStatusUI
		{
			get => syncStatusUI;
			set
			{
				// For some reason this being null will cause a crash with bindings
				value ??= new CloudDriveSyncStatusUI();
				if (SetProperty(ref syncStatusUI, value))
				{
					OnPropertyChanged(nameof(SyncStatusString));
					OnPropertyChanged(nameof(ItemTooltipText));
				}
			}
		}

		// This is used to avoid passing a null value to AutomationProperties.Name, which causes a crash
		public string SyncStatusString
		{
			get => string.IsNullOrEmpty(SyncStatusUI?.SyncStatusString) ? Strings.CloudDriveSyncStatus_Unknown.GetLocalizedResource() : SyncStatusUI.SyncStatusString;
		}

		private BitmapImage? fileImage;
		public BitmapImage? FileImage
		{
			get => fileImage;
			set
			{
				if (SetProperty(ref fileImage, value) && value is BitmapImage)
					LoadFileIcon = true;
			}
		}

		public bool IsItemPinnedToStart
		{
			get
			{
				var targetPath = (this as IShortcutItem)?.TargetPath;
				return StartMenuService.IsPinned(!string.IsNullOrEmpty(targetPath) ? targetPath : this.GetRequiredPath());
			}
		}

		private BitmapImage? iconOverlay;
		public BitmapImage? IconOverlay
		{
			get => iconOverlay;
			set
			{
				if (value is not null)
				{
					SetProperty(ref iconOverlay, value);
				}
			}
		}

		private BitmapImage? shieldIcon;
		public BitmapImage? ShieldIcon
		{
			get => shieldIcon;
			set
			{
				if (value is not null)
				{
					SetProperty(ref shieldIcon, value);
				}
			}
		}

		private string? itemPath;
		public string? ItemPath
		{
			get => itemPath;
			set
			{
				if (!SetProperty(ref itemPath, value))
					return;

				OnPropertyChanged(nameof(Name));

				// The property values belong to the previous path
				if (ShellPropertyValues is not null)
					_ = ShellPropertyValueLoader.ReloadAsync(this);
			}
		}

		private string? itemNameRaw;
		public string? ItemNameRaw
		{
			get => itemNameRaw;
			set
			{
				if (SetProperty(ref itemNameRaw, value))
				{
					OnPropertyChanged(nameof(Name));
				}
			}
		}

		public virtual string? Name
		{
			get
			{
				if (PrimaryItemAttribute == StorageItemTypes.File)
				{
					var nameWithoutExtension = Path.GetFileNameWithoutExtension(itemNameRaw);
					if (!string.IsNullOrEmpty(nameWithoutExtension) && !UserSettingsService.FoldersSettingsService.ShowFileExtensions)
					{
						return nameWithoutExtension;
					}
				}
				return itemNameRaw;
			}
		}

		private string? itemType;
		public string? ItemType
		{
			get => itemType;
			set
			{
				if (value is not null)
				{
					SetProperty(ref itemType, value);
				}
			}
		}

		public string? FileExtension { get; set; }

		private string? fileSize;
		public string? FileSize
		{
			get => fileSize;
			set
			{
				SetProperty(ref fileSize, value);
				OnPropertyChanged(nameof(FileSizeDisplay));
				OnPropertyChanged(nameof(ShowViewSizeButton));
				OnPropertyChanged(nameof(SizeText));
			}
		}

		public string FileSizeDisplay => string.IsNullOrEmpty(FileSize) ? Strings.ItemSizeNotCalculated.GetLocalizedResource() : FileSize;

		public bool ShowViewSizeButton => !IsCalculatingSize && string.IsNullOrEmpty(FileSize) && PrimaryItemAttribute == StorageItemTypes.Folder;

		public string? SizeText => ShowCalculatingText ? Strings.Calculating.GetLocalizedResource() : FileSize;

		private bool isCalculatingSize;
		public bool IsCalculatingSize
		{
			get => isCalculatingSize;
			set
			{
				SetProperty(ref isCalculatingSize, value);
				OnPropertyChanged(nameof(ShowViewSizeButton));
			}
		}

		private bool showCalculatingText;
		public bool ShowCalculatingText
		{
			get => showCalculatingText;
			set
			{
				SetProperty(ref showCalculatingText, value);
				OnPropertyChanged(nameof(SizeText));
			}
		}

		public long FileSizeBytes { get; set; }

		private string? itemDateModified;
		public string? ItemDateModified
		{
			get => itemDateModified ??= dateTimeFormatter.ToShortLabel(itemDateModifiedReal);
			private set => SetProperty(ref itemDateModified, value);
		}

		private string? itemDateCreated;
		public string? ItemDateCreated
		{
			get => itemDateCreated ??= dateTimeFormatter.ToShortLabel(itemDateCreatedReal);
			private set => SetProperty(ref itemDateCreated, value);
		}

		private string? itemDateAccessed;
		public string? ItemDateAccessed
		{
			get => itemDateAccessed ??= dateTimeFormatter.ToShortLabel(itemDateAccessedReal);
			private set => SetProperty(ref itemDateAccessed, value);
		}

		private DateTimeOffset itemDateModifiedReal;
		public DateTimeOffset ItemDateModifiedReal
		{
			get => itemDateModifiedReal;
			set
			{
				itemDateModifiedReal = value;
				ItemDateModified = null;
			}
		}

		private DateTimeOffset itemDateCreatedReal;
		public DateTimeOffset ItemDateCreatedReal
		{
			get => itemDateCreatedReal;
			set
			{
				itemDateCreatedReal = value;
				ItemDateCreated = null;
			}
		}

		private DateTimeOffset itemDateAccessedReal;
		public DateTimeOffset ItemDateAccessedReal
		{
			get => itemDateAccessedReal;
			set
			{
				itemDateAccessedReal = value;
				ItemDateAccessed = null;
			}
		}

		private ObservableCollection<FileProperty>? itemProperties;
		public ObservableCollection<FileProperty>? ItemProperties
		{
			get => itemProperties;
			set => SetProperty(ref itemProperties, value);
		}

		private bool showDriveStorageDetails;
		public bool ShowDriveStorageDetails
		{
			get => showDriveStorageDetails;
			set => SetProperty(ref showDriveStorageDetails, value);
		}

		private ByteSize maxSpace;
		public ByteSize MaxSpace
		{
			get => maxSpace;
			set => SetProperty(ref maxSpace, value);

		}

		private ByteSize spaceUsed;
		public ByteSize SpaceUsed
		{
			get => spaceUsed;
			set => SetProperty(ref spaceUsed, value);

		}

		private string? imageDimensions;
		public string? ImageDimensions
		{
			get => imageDimensions;
			set => SetProperty(ref imageDimensions, value);
		}

		private string? fileVersion;
		public string? FileVersion
		{
			get => fileVersion;
			set => SetProperty(ref fileVersion, value);
		}

		private string? mediaDuration;
		public string? MediaDuration
		{
			get => mediaDuration;
			set => SetProperty(ref mediaDuration, value);
		}

		/// <summary>
		/// Contextual property that changes based on the item type.
		/// </summary>
		private string? contextualProperty;
		public string? ContextualProperty
		{
			get => contextualProperty;
			set => SetProperty(ref contextualProperty, value);
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="ListedItem" /> class.
		/// </summary>
		/// <param name="folderRelativeId"></param>
		public ListedItem(string? folderRelativeId) => FolderRelativeId = folderRelativeId;

		// Parameterless constructor for JsonConvert
		public ListedItem() { }

		private ObservableCollection<FileProperty>? fileDetails;
		public ObservableCollection<FileProperty>? FileDetails
		{
			get => fileDetails;
			set => SetProperty(ref fileDetails, value);
		}

		public override string ToString()
		{
			string suffix;
			if (IsRecycleBinItem)
			{
				suffix = Strings.RecycleBinItemAutomation.GetLocalizedResource();
			}
			else if (IsShortcut)
			{
				suffix = Strings.ShortcutItemAutomation.GetLocalizedResource();
			}
			else if (IsLibrary)
			{
				suffix = Strings.Library.GetLocalizedResource();
			}
			else
			{
				suffix = PrimaryItemAttribute == StorageItemTypes.File ? Strings.Folder.GetLocalizedResource() : "FolderItemAutomation".GetLocalizedResource();
			}

			return $"{Name}, {suffix}";
		}

		public bool IsFolder => PrimaryItemAttribute is StorageItemTypes.Folder;
		public bool IsRecycleBinItem => this is RecycleBinItem;
		public bool IsShortcut => this is IShortcutItem;
		public bool IsLibrary => this is LibraryItem;
		public bool IsLinkItem => IsShortcut && ((IShortcutItem)this).IsUrl;
		public bool IsFtpItem => this is FtpItem;
		public bool IsArchive => this is ZipItem;
		public bool IsAlternateStream => this is AlternateStreamItem;
		public bool IsGitItem => this is IGitItem;
		public virtual bool IsExecutable => !IsFolder && FileExtensionHelpers.IsExecutableFile(Path.GetExtension(ItemPath));
		public virtual bool IsScriptFile => !IsFolder && FileExtensionHelpers.IsScriptFile(Path.GetExtension(ItemPath));
		public bool IsPinned => App.QuickAccessManager.Model.PinnedFolders.Contains(this.GetRequiredPath());
		public bool IsDriveRoot => ItemPath == PathNormalization.GetPathRoot(ItemPath);
		public bool IsElevationRequired { get; set; }

		private BaseStorageFile? itemFile;
		public BaseStorageFile? ItemFile
		{
			get => itemFile;
			set => SetProperty(ref itemFile, value);
		}

		// This is a hack used because x:Bind casting did not work properly
		public RecycleBinItem? AsRecycleBinItem => this as RecycleBinItem;

		public GitItem? AsGitItem => this as GitItem;

		public string? Key { get; set; }

		public virtual bool IsRealChanges => (itemDateAccessed is not null && itemDateAccessed != dateTimeFormatter.ToShortLabel(ItemDateAccessedReal))
			|| (itemDateCreated is not null && itemDateCreated != dateTimeFormatter.ToShortLabel(ItemDateCreatedReal))
			|| (itemDateModified is not null && itemDateModified != dateTimeFormatter.ToShortLabel(ItemDateModifiedReal));

		/// <summary>
		/// Gets whether the shown relative date labels were already fixed dates at the specified time, so they can't change anymore.
		/// </summary>
		public virtual bool AreDateLabelsFinal(DateTimeOffset since)
			=> IsDateLabelFinal(itemDateAccessed, ItemDateAccessedReal, since)
			&& IsDateLabelFinal(itemDateCreated, ItemDateCreatedReal, since)
			&& IsDateLabelFinal(itemDateModified, ItemDateModifiedReal, since);

		// Mirrors ApplicationDateTimeFormatter: dates out of range or a week old or more are shown without a relative part
		protected static bool IsDateLabelFinal(string? label, DateTimeOffset date, DateTimeOffset since)
			=> label is null || date.Year is <= 1601 or >= 9999 || (since - date).TotalDays >= 7;

		public virtual void UpdateReal()
		{
			if (itemDateAccessed is not null)
				ItemDateAccessed = dateTimeFormatter.ToShortLabel(ItemDateAccessedReal);
			if (itemDateCreated is not null)
				ItemDateCreated = dateTimeFormatter.ToShortLabel(ItemDateCreatedReal);
			if (itemDateModified is not null)
				ItemDateModified = dateTimeFormatter.ToShortLabel(ItemDateModifiedReal);
		}

		/// <summary>
		/// Manually check if a folder path contains child items,
		/// updating the ContainsFilesOrFolders property from its default value of true
		/// </summary>
		public void UpdateContainsFilesFolders()
		{
			ContainsFilesOrFolders = FolderHelpers.CheckForFilesFolders(this.GetRequiredPath());
		}
	}

	public sealed partial class RecycleBinItem : ListedItem
	{
		public RecycleBinItem(string? folderRelativeId) : base(folderRelativeId)
		{
		}

		private string? itemDateDeleted;
		public string? ItemDateDeleted
		{
			get => itemDateDeleted;
			private set
			{
				SetProperty(ref itemDateDeleted, value);
			}
		}

		public DateTimeOffset ItemDateDeletedReal
		{
			get => itemDateDeletedReal;
			set
			{
				ItemDateDeleted = dateTimeFormatter.ToShortLabel(value);
				itemDateDeletedReal = value;
			}
		}


		public override bool IsRealChanges => base.IsRealChanges
			|| ItemDateDeleted != dateTimeFormatter.ToShortLabel(ItemDateDeletedReal);

		public override bool AreDateLabelsFinal(DateTimeOffset since)
			=> base.AreDateLabelsFinal(since) && IsDateLabelFinal(ItemDateDeleted, ItemDateDeletedReal, since);

		public override void UpdateReal()
		{
			base.UpdateReal();

			ItemDateDeleted = dateTimeFormatter.ToShortLabel(ItemDateDeletedReal);
		}

		private DateTimeOffset itemDateDeletedReal;

		// For recycle bin elements (path + name)
		public string? ItemOriginalPath { get; set; }

		// For recycle bin elements (path)
		public string? ItemOriginalFolder => Path.IsPathRooted(ItemOriginalPath) ? Path.GetDirectoryName(ItemOriginalPath) : ItemOriginalPath;

		public string? ItemOriginalFolderName => Path.GetFileName(ItemOriginalFolder);
	}

	public sealed partial class FtpItem : ListedItem
	{
		public FtpItem(FtpListItem item, string folder) : base(null)
		{
			var isFile = item.Type == FtpObjectType.File;
			ItemDateCreatedReal = item.RawCreated < DateTime.FromFileTimeUtc(0) ? DateTimeOffset.MinValue : item.RawCreated;
			ItemDateModifiedReal = item.RawModified < DateTime.FromFileTimeUtc(0) ? DateTimeOffset.MinValue : item.RawModified;
			ItemNameRaw = item.Name;
			FileExtension = Path.GetExtension(item.Name);
			ItemPath = PathNormalization.Combine(folder, item.Name);
			PrimaryItemAttribute = isFile ? StorageItemTypes.File : StorageItemTypes.Folder;
			ItemPropertiesInitialized = false;

			var itemType = isFile ? Strings.File.GetLocalizedResource() : Strings.Folder.GetLocalizedResource();
			if (isFile && item.Name.Contains('.', StringComparison.Ordinal))
			{
				itemType = FileExtension.Trim('.') + " " + itemType;
			}

			ItemType = itemType;
			FileSizeBytes = item.Size;
			ContainsFilesOrFolders = !isFile;
			FileImage = null;
			FileSize = isFile ? FileSizeBytes.ToSizeString() : string.Empty;
			Opacity = 1;
			IsHiddenItem = false;
		}

		public async Task<IStorageItem> ToStorageItem()
		{
			var path = this.GetRequiredPath();
			var name = ItemNameRaw ?? throw new InvalidOperationException("The FTP item does not have a name.");

			return PrimaryItemAttribute switch
			{
				StorageItemTypes.File => await new Utils.Storage.FtpStorageFile(path, name, ItemDateCreatedReal).ToStorageFileAsync(),
				StorageItemTypes.Folder => new Utils.Storage.FtpStorageFolder(path, name, ItemDateCreatedReal),
				_ => throw new InvalidDataException("The FTP item has an unsupported storage type."),
			};
		}
	}

	public sealed partial class ShortcutItem : ListedItem, IShortcutItem
	{
		public ShortcutItem(string? folderRelativeId) : base(folderRelativeId)
		{
		}

		// Parameterless constructor for JsonConvert
		public ShortcutItem() : base()
		{ }

		// For shortcut elements (.lnk and .url)
		public string? TargetPath { get; set; }

		public override string? Name
			=> IsSymLink ? base.Name : Path.GetFileNameWithoutExtension(ItemNameRaw); // Always hide extension for shortcuts

		public string? Arguments { get; set; }
		public string? WorkingDirectory { get; set; }
		public bool RunAsAdmin { get; set; }
		public SHOW_WINDOW_CMD ShowWindowCommand { get; set; }
		public bool IsUrl { get; set; }
		public bool IsSymLink { get; set; }
		public override bool IsScriptFile => FileExtensionHelpers.IsScriptFile(TargetPath);
		public override bool IsExecutable => FileExtensionHelpers.IsExecutableFile(TargetPath, true);
	}

	public sealed partial class ZipItem : ListedItem
	{
		public ZipItem(string? folderRelativeId) : base(folderRelativeId)
		{
		}

		public override string? Name
		{
			get
			{
				var nameWithoutExtension = Path.GetFileNameWithoutExtension(ItemNameRaw);
				if (!string.IsNullOrEmpty(nameWithoutExtension) && !UserSettingsService.FoldersSettingsService.ShowFileExtensions)
				{
					return nameWithoutExtension;
				}
				return ItemNameRaw;
			}
		}

		// Parameterless constructor for JsonConvert
		public ZipItem() : base()
		{ }
	}

	public sealed partial class LibraryItem : ListedItem
	{
		public LibraryItem(LibraryLocationItem library) : base(null)
		{
			ItemPath = library.Path;
			ItemNameRaw = library.Text;
			PrimaryItemAttribute = StorageItemTypes.Folder;
			ItemType = Strings.Library.GetLocalizedResource();
			LoadCustomIcon = true;
			CustomIcon = library.Icon;
			//CustomIconSource = library.IconSource;
			LoadFileIcon = true;

			IsEmpty = library.IsEmpty;
			DefaultSaveFolder = library.DefaultSaveFolder;
			Folders = library.Folders;
		}

		public bool IsEmpty { get; }

		public string? DefaultSaveFolder { get; }

		public override string? Name => ItemNameRaw;

		public ReadOnlyCollection<string> Folders { get; }
	}

	public sealed partial class AlternateStreamItem : ListedItem
	{
		public string MainStreamPath
		{
			get
			{
				var path = this.GetRequiredPath();
				return path.Substring(0, path.LastIndexOf(':'));
			}
		}
		public string MainStreamName => Path.GetFileName(MainStreamPath);

		public override string? Name
		{
			get
			{
				var nameWithoutExtension = Path.GetFileNameWithoutExtension(ItemNameRaw);
				var mainStreamNameWithoutExtension = Path.GetFileNameWithoutExtension(MainStreamName);
				if (!UserSettingsService.FoldersSettingsService.ShowFileExtensions)
				{
					return $"{(string.IsNullOrEmpty(mainStreamNameWithoutExtension) ? MainStreamName : mainStreamNameWithoutExtension)}:{(string.IsNullOrEmpty(nameWithoutExtension) ? ItemNameRaw : nameWithoutExtension)}";
				}
				return $"{MainStreamName}:{ItemNameRaw}";
			}
		}
	}

	public partial class GitItem : ListedItem, IGitItem
	{
		private volatile int statusPropertiesInitialized = 0;
		public bool StatusPropertiesInitialized
		{
			get => statusPropertiesInitialized == 1;
			set => Interlocked.Exchange(ref statusPropertiesInitialized, value ? 1 : 0);
		}

		private volatile int commitPropertiesInitialized = 0;
		public bool CommitPropertiesInitialized
		{
			get => commitPropertiesInitialized == 1;
			set => Interlocked.Exchange(ref commitPropertiesInitialized, value ? 1 : 0);
		}

		private Style? _UnmergedGitStatusIcon;
		public Style? UnmergedGitStatusIcon
		{
			get => _UnmergedGitStatusIcon;
			set => SetProperty(ref _UnmergedGitStatusIcon, value);
		}

		private string? _UnmergedGitStatusName;
		public string? UnmergedGitStatusName
		{
			get => _UnmergedGitStatusName;
			set => SetProperty(ref _UnmergedGitStatusName, value);
		}

		private DateTimeOffset? _GitLastCommitDate;
		public DateTimeOffset? GitLastCommitDate
		{
			get => _GitLastCommitDate;
			set
			{
				SetProperty(ref _GitLastCommitDate, value);
				GitLastCommitDateHumanized = CreateGitLastCommitDateHumanized(value);
			}
		}


		public override bool IsRealChanges => base.IsRealChanges
			|| GitLastCommitDateHumanized != CreateGitLastCommitDateHumanized(GitLastCommitDate);

		public override bool AreDateLabelsFinal(DateTimeOffset since)
			=> base.AreDateLabelsFinal(since) && (GitLastCommitDate is not { } date || IsDateLabelFinal(GitLastCommitDateHumanized, date, since));

		public override void UpdateReal()
		{
			base.UpdateReal();

			GitLastCommitDateHumanized = CreateGitLastCommitDateHumanized(GitLastCommitDate);
		}

		private string CreateGitLastCommitDateHumanized(DateTimeOffset? dateTimeOffset)
		{
			return dateTimeOffset is DateTimeOffset dto ? dateTimeFormatter.ToShortLabel(dto) : "";
		}

		private string? _GitLastCommitDateHumanized;
		public string? GitLastCommitDateHumanized
		{
			get => _GitLastCommitDateHumanized;
			set => SetProperty(ref _GitLastCommitDateHumanized, value);
		}

		private string? _GitLastCommitMessage;
		public string? GitLastCommitMessage
		{
			get => _GitLastCommitMessage;
			set => SetProperty(ref _GitLastCommitMessage, value);
		}

		private string? _GitCommitAuthor;
		public string? GitLastCommitAuthor
		{
			get => _GitCommitAuthor;
			set => SetProperty(ref _GitCommitAuthor, value);
		}

		private string? _GitLastCommitSha;
		public string? GitLastCommitSha
		{
			get => _GitLastCommitSha;
			set => SetProperty(ref _GitLastCommitSha, value);
		}

		private string? _GitLastCommitFullSha;
		public string? GitLastCommitFullSha
		{
			get => _GitLastCommitFullSha;
			set => SetProperty(ref _GitLastCommitFullSha, value);
		}
	}
	public sealed partial class GitShortcutItem : GitItem, IShortcutItem
	{
		public string? TargetPath { get; set; }

		public override string Name
			=> IsSymLink ? base.Name! : Path.GetFileNameWithoutExtension(ItemNameRaw)!; // Always hide extension for shortcuts

		public string? Arguments { get; set; }
		public string? WorkingDirectory { get; set; }
		public bool RunAsAdmin { get; set; }
		public SHOW_WINDOW_CMD ShowWindowCommand { get; set; }
		public bool IsUrl { get; set; }
		public bool IsSymLink { get; set; }
		public override bool IsScriptFile => FileExtensionHelpers.IsScriptFile(TargetPath);
		public override bool IsExecutable => FileExtensionHelpers.IsExecutableFile(TargetPath, true);
	}
	public interface IGitItem : IListedItem
	{
		public bool StatusPropertiesInitialized { get; set; }
		public bool CommitPropertiesInitialized { get; set; }

		public Style? UnmergedGitStatusIcon { get; set; }

		public string? UnmergedGitStatusName { get; set; }

		public DateTimeOffset? GitLastCommitDate { get; set; }

		public string? GitLastCommitDateHumanized { get; set; }

		public string? GitLastCommitMessage { get; set; }

		public string? GitLastCommitAuthor { get; set; }

		public string? GitLastCommitSha { get; set; }

		public string? GitLastCommitFullSha { get; set; }
	}
	public interface IShortcutItem : IListedItem
	{
		public string? TargetPath { get; set; }
		public string? Arguments { get; set; }
		public string? WorkingDirectory { get; set; }
		public bool RunAsAdmin { get; set; }
		public SHOW_WINDOW_CMD ShowWindowCommand { get; set; }
		public bool IsUrl { get; set; }
		public bool IsSymLink { get; set; }
	}
}
