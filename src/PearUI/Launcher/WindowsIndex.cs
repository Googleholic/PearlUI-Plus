using System.Data.OleDb;
using System.Runtime.InteropServices;

namespace PearUI.Launcher;

/// <summary>The Windows Search index: what it covers, and names from it. Asks another program: never on the UI thread.</summary>
internal static class WindowsIndex
{
    /// <summary>Whether everything in this folder is in it. Windows can leave folders out in the middle of a drive: then it is not.</summary>
    public static bool Covers(string folder)
    {
        object manager = null, catalog = null, scope = null;
        try
        {
            manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("7D096C5F-AC08-4F1F-BEB7-5C22C517CE39"))!);
            catalog = ((ISearchManager)manager).GetCatalog("SystemIndex");
            scope = ((ISearchCatalogManager)catalog).GetCrawlScopeManager();
            string address = "file:///" + folder.TrimEnd('\\') + "\\";
            var s = (ISearchCrawlScopeManager)scope;
            return s.IncludedInCrawlScope(address) != 0 && s.HasChildScopeRule(address) == 0;
        }
        catch { return false; }   // switched off, or a drive it does not know
        finally { foreach (object o in new[] { scope, catalog, manager }) if (o != null) Marshal.ReleaseComObject(o); }
    }

    public static List<FileHit> Search(IReadOnlyList<string> words, IReadOnlyList<string> folders, int most, CancellationToken ct)
    {
        var hits = new List<FileHit>();
        if (words.Count == 0 || folders.Count == 0 || ct.IsCancellationRequested) return hits;
        string scopes = string.Join(" OR ", folders.Select(f => $"SCOPE='file:{f.Replace('\\', '/').Replace("'", "''")}'"));
        string names = string.Join(" AND ", words.Select(w => $"\"{w}*\""));
        string sql = $"SELECT TOP {most} System.ItemPathDisplay, System.ItemType, System.DateModified FROM SYSTEMINDEX " +
                     $"WHERE ({scopes}) AND CONTAINS(System.FileName, '{names}') ORDER BY System.DateModified DESC";
        try
        {
            using var conn = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            conn.Open();
            if (ct.IsCancellationRequested) return hits;
            using var cmd = new OleDbCommand(sql, conn);
            using var reader = cmd.ExecuteReader();
            while (reader != null && !ct.IsCancellationRequested && reader.Read())
            {
                if (reader.IsDBNull(0)) continue;
                string path = reader.GetString(0);
                if (path.Length < 3 || path[1] != ':' || FileNoise.Inside(path[..3], path)) continue;
                bool folder = !reader.IsDBNull(1) && reader.GetString(1) == "Directory";
                int days = reader.IsDBNull(2) ? int.MaxValue : (int)(DateTime.UtcNow - reader.GetDateTime(2)).TotalDays;
                double score = FileRank.Score(System.IO.Path.GetFileName(path), words, folder, days, path.Count(c => c == '\\') - 1, w => path.Contains(w, StringComparison.OrdinalIgnoreCase));
                hits.Add(new FileHit(path, folder, Math.Max(score, 20)));   // Windows splits names into words in ways of its own: what it finds counts
            }
        }
        catch { /* Windows Search not available */ }
        return hits;
    }

    // The order of the methods is the one in SearchAPI.h. What is not used here only holds its place, and is never called.
    [ComImport, Guid("AB310581-AC80-11D1-8DF3-00C04FB6EF69"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISearchManager
    {
        void GetIndexerVersionStr(); void GetIndexerVersion(); void GetParameter(); void SetParameter(); void ProxyName(); void BypassList(); void SetProxy();
        [return: MarshalAs(UnmanagedType.IUnknown)] object GetCatalog([MarshalAs(UnmanagedType.LPWStr)] string name);
    }

    [ComImport, Guid("AB310581-AC80-11D1-8DF3-00C04FB6EF50"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISearchCatalogManager
    {
        void Name(); void GetParameter(); void SetParameter(); void GetCatalogStatus(); void Reset(); void Reindex(); void ReindexMatchingURLs(); void ReindexSearchRoot();
        void PutConnectTimeout(); void GetConnectTimeout(); void PutDataTimeout(); void GetDataTimeout(); void NumberOfItems(); void NumberOfItemsToIndex(); void URLBeingIndexed();
        void GetURLIndexingState(); void GetPersistentItemsChangedSink(); void RegisterViewForNotification(); void GetItemsChangedSink(); void UnregisterViewForNotification();
        void SetExtensionClusion(); void EnumerateExcludedExtensions(); void GetQueryHelper(); void PutDiacriticSensitivity(); void GetDiacriticSensitivity();
        [return: MarshalAs(UnmanagedType.IUnknown)] object GetCrawlScopeManager();
    }

    [ComImport, Guid("AB310581-AC80-11D1-8DF3-00C04FB6EF55"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISearchCrawlScopeManager
    {
        void AddDefaultScopeRule(); void AddRoot(); void RemoveRoot(); void EnumerateRoots(); void AddHierarchicalScope(); void AddUserScopeRule(); void RemoveScopeRule(); void EnumerateScopeRules();
        int HasParentScopeRule([MarshalAs(UnmanagedType.LPWStr)] string url);
        int HasChildScopeRule([MarshalAs(UnmanagedType.LPWStr)] string url);
        int IncludedInCrawlScope([MarshalAs(UnmanagedType.LPWStr)] string url);
    }
}
