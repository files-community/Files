// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Com;
using Windows.Win32.System.Search;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace Files.Storage
{
	/// <summary>
	/// Reads the results of a query to the Windows Search index together with their details, instead of opening each item.
	/// </summary>
	public sealed unsafe class WindowsSearchReader : IDisposable
	{
		private const int MaxPathLength = 32768;
		private const int RowBatchSize = 500;

		private const string Columns = "System.ItemUrl, System.FileAttributes, System.Size, System.DateCreated, System.DateModified";

		// DBGUID_DEFAULT
		private static readonly Guid defaultDialect = new("C8B521FB-5CF3-11CE-ADE5-00AA0044773D");

		private readonly nuint[] rows = new nuint[RowBatchSize];
		private readonly IRowset rowset;
		private readonly HACCESSOR accessor;
		private Row* row;
		private nuint rowCount;
		private nuint rowIndex;
		private bool isLastBatch;

		[StructLayout(LayoutKind.Sequential)]
		private struct Row
		{
			public DBSTATUSENUM PathStatus;
			public DBSTATUSENUM AttributesStatus;
			public DBSTATUSENUM SizeStatus;
			public DBSTATUSENUM CreatedStatus;
			public DBSTATUSENUM ModifiedStatus;
			public uint Attributes;
			public nuint PathLength;
			public long Size;
			public FILETIME Created;
			public FILETIME Modified;
			public fixed char Path[MaxPathLength];
		}

		/// <param name="folderPath">The folder to search in, including its subfolders.</param>
		/// <param name="query">The query, in the Advanced Query Syntax.</param>
		/// <param name="maxItemCount">The number of best matches to return, or 0 for all the results.</param>
		public WindowsSearchReader(string folderPath, string query, int maxItemCount)
		{
			rowset = Execute(GetSql(folderPath, query, maxItemCount));
			row = (Row*)NativeMemory.AllocZeroed((nuint)sizeof(Row));

			try
			{
				accessor = CreateAccessor();
			}
			catch
			{
				Dispose();
				throw;
			}
		}

		/// <summary>
		/// Reads the next result.
		/// </summary>
		/// <param name="path">The path of the item.</param>
		/// <param name="findData">The details of the item. The attributes are 0 if they aren't in the index.</param>
		/// <returns>False when there are no more results.</returns>
		public bool Read([NotNullWhen(true)] out string? path, out WIN32_FIND_DATAW findData)
		{
			ObjectDisposedException.ThrowIf(row is null, this);

			while (rowIndex < rowCount || ReadRows())
			{
				rowset.GetData(rows[rowIndex++], accessor, row).ThrowOnFailure();
				if (row->PathStatus is DBSTATUSENUM.DBSTATUS_S_OK && TryGetPath(new(row->Path, (int)(row->PathLength / sizeof(char))), out path))
				{
					findData = GetFindData(path);
					return true;
				}
			}

			path = null;
			findData = default;
			return false;
		}

		public void Dispose()
		{
			if (row is null)
				return;

			ReleaseRows();
			if (!accessor.IsNull)
				((IAccessor)rowset).ReleaseAccessor(accessor, null);

			((object)rowset as ComObject)?.FinalRelease();

			NativeMemory.Free(row);
			row = null;
		}

		private bool ReadRows()
		{
			ReleaseRows();
			if (isLastBatch)
				return false;

			fixed (nuint* pRows = rows)
			{
				var ppRows = pRows;
				var result = rowset.GetNextRows(0, 0, RowBatchSize, out rowCount, &ppRows).ThrowOnFailure();
				isLastBatch = result != HRESULT.S_OK; // DB_S_ENDOFROWSET
			}

			return rowCount > 0;
		}

		private void ReleaseRows()
		{
			if (rowCount > 0)
				rowset.ReleaseRows(rowCount, rows, null!, null!, null!);

			rowCount = 0;
			rowIndex = 0;
		}

		private static string GetSql(string folderPath, string query, int maxItemCount)
		{
			PInvoke.CoCreateInstance(typeof(CSearchManager).GUID, null, CLSCTX.CLSCTX_LOCAL_SERVER, out ISearchManager? manager).ThrowOnFailure();
			manager!.GetCatalog("SystemIndex", out var catalog).ThrowOnFailure();
			catalog.GetQueryHelper(out var helper).ThrowOnFailure();

			helper.put_QuerySelectColumns(Columns).ThrowOnFailure();
			helper.put_QueryWhereRestrictions($"AND SCOPE='file:{folderPath.Replace("'", "''")}'").ThrowOnFailure();
			if (maxItemCount > 0)
			{
				helper.put_QueryMaxResults(maxItemCount).ThrowOnFailure();
				helper.put_QuerySorting("System.Search.Rank DESC").ThrowOnFailure();
			}

			helper.GenerateSQLFromUserQuery(query, out var sql).ThrowOnFailure();
			try
			{
				return sql.ToString();
			}
			finally
			{
				PInvoke.CoTaskMemFree(sql);
			}
		}

		private static IRowset Execute(string sql)
		{
			PInvoke.CoCreateInstance(CLSID.CLSID_CollatorDataSource, null, CLSCTX.CLSCTX_INPROC_SERVER, out IDBInitialize? dataSource).ThrowOnFailure();
			dataSource!.Initialize().ThrowOnFailure();

			((IDBCreateSession)dataSource).CreateSession(null, typeof(IDBCreateCommand).GUID, out var session).ThrowOnFailure();
			((IDBCreateCommand)session).CreateCommand(null, typeof(ICommandText).GUID, out var commandObject).ThrowOnFailure();

			var command = (ICommandText)commandObject;
			command.SetCommandText(defaultDialect, sql).ThrowOnFailure();

			// Uniquely owned, so the results can be released without waiting for the garbage collector
			var rowsetId = typeof(IRowset).GUID;
			IUnknown* pRowset = null;
			command.Execute(null!, &rowsetId, null, null, &pRowset).ThrowOnFailure();
			try
			{
				return UniqueComInterfaceMarshaller<IRowset>.ConvertToManaged(pRowset)!;
			}
			finally
			{
				UniqueComInterfaceMarshaller<IRowset>.Free(pRowset);
			}
		}

		// Tells the index where to write the columns of a row
		private HACCESSOR CreateAccessor()
		{
			DBBINDING[] bindings =
			[
				CreateBinding(1, (int)DBTYPEENUM.DBTYPE_WSTR, row->Path, MaxPathLength * sizeof(char), &row->PathStatus),
				CreateBinding(2, (int)DBTYPEENUM.DBTYPE_UI4, &row->Attributes, sizeof(uint), &row->AttributesStatus),
				CreateBinding(3, (int)DBTYPEENUM.DBTYPE_UI8, &row->Size, sizeof(long), &row->SizeStatus),
				CreateBinding(4, (int)DBTYPEENUM20.DBTYPE_FILETIME, &row->Created, sizeof(long), &row->CreatedStatus),
				CreateBinding(5, (int)DBTYPEENUM20.DBTYPE_FILETIME, &row->Modified, sizeof(long), &row->ModifiedStatus),
			];
			bindings[0].dwPart |= (uint)DBPARTENUM.DBPART_LENGTH;
			bindings[0].obLength = GetOffset(&row->PathLength);

			((IAccessor)rowset).CreateAccessor((uint)DBACCESSORFLAGSENUM.DBACCESSOR_ROWDATA, bindings, (nuint)sizeof(Row), out var handle).ThrowOnFailure();
			return handle;

			DBBINDING CreateBinding(nuint column, int type, void* field, nuint size, DBSTATUSENUM* status) => new()
			{
				iOrdinal = column,
				wType = (ushort)type,
				dwPart = (uint)(DBPARTENUM.DBPART_VALUE | DBPARTENUM.DBPART_STATUS),
				obValue = GetOffset(field),
				obStatus = GetOffset(status),
				cbMaxLen = size,
			};

			nuint GetOffset(void* field)
				=> (nuint)((byte*)field - (byte*)row);
		}

		// "file:C:/Folder/File.txt" -> "C:\Folder\File.txt"
		private static bool TryGetPath(ReadOnlySpan<char> url, [NotNullWhen(true)] out string? path)
		{
			const string scheme = "file:";

			path = url.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) ? url[scheme.Length..].ToString().Replace('/', '\\') : null;
			return path is not null;
		}

		private WIN32_FIND_DATAW GetFindData(string path)
		{
			var size = row->SizeStatus is DBSTATUSENUM.DBSTATUS_S_OK ? row->Size : 0;
			return new()
			{
				dwFileAttributes = row->AttributesStatus is DBSTATUSENUM.DBSTATUS_S_OK ? row->Attributes : 0,
				ftCreationTime = row->CreatedStatus is DBSTATUSENUM.DBSTATUS_S_OK ? row->Created : default,
				ftLastWriteTime = row->ModifiedStatus is DBSTATUSENUM.DBSTATUS_S_OK ? row->Modified : default,
				nFileSizeHigh = (uint)(size >> 32),
				nFileSizeLow = (uint)size,
				cFileName = SystemIO.Path.GetFileName(path),
			};
		}
	}
}
