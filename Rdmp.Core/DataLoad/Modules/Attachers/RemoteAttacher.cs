// Copyright (c) The University of Dundee 2018-2025
// This file is part of the Research Data Management Platform (RDMP).
// RDMP is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.
// RDMP is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
// You should have received a copy of the GNU General Public License along with RDMP. If not, see <https://www.gnu.org/licenses/>.
// Copyright (c) The University of Dundee 2018-2025
// This file is part of the Research Data Management Platform (RDMP).
// RDMP is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.
// RDMP is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
// You should have received a copy of the GNU General Public License along with RDMP. If not, see <https://www.gnu.org/licenses/>.
using FAnsi;
using FAnsi.Discovery;
using FAnsi.Discovery.QuerySyntax;
using Rdmp.Core.Curation.Data;
using Rdmp.Core.Curation.Data.DataLoad;
using Rdmp.Core.DataFlowPipeline;
using Rdmp.Core.DataLoad.Engine.Attachers;
using Rdmp.Core.DataLoad.Engine.Job;
using Rdmp.Core.ReusableLibraryCode.Checks;
using Rdmp.Core.ReusableLibraryCode.Progress;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rdmp.Core.DataLoad.Modules.Attachers;

/// <summary>
/// Root class to facilitate the Table and Database remote attachers.
/// </summary>
public class RemoteAttacher : Attacher, IPluginAttacher
{

    public RemoteAttacher(bool requestsExternalDatabaseCreation = true) : base(requestsExternalDatabaseCreation) { }
    public RemoteAttacher() : base(true) { }
    [DemandsInitialization("How far back to pull data from")]
    public AttacherHistoricalDurations HistoricalFetchDuration { get; set; }

    [DemandsInitialization("Which column in the remote table can be used to perform time-based data selection")]
    public string RemoteTableDateColumn { get; set; }

    [DemandsInitialization("Option name for the Date colunn table within RDMP if it differs from the remote table e.g Due to joins")]
    public string RawTableDateColumn { get; set; }

    private readonly string RemoteTableDateFormat = "yyyy-MM-dd HH:mm:ss.fff";

    [DemandsInitialization("Earliest date when using a custom fetch duration")]
    public DateTime CustomFetchDurationStartDate { get; set; }

    [DemandsInitialization("Latest date when using a custom fetch duration")]
    public DateTime CustomFetchDurationEndDate { get; set; }

    [DemandsInitialization("The Current Start Date for procedural fetching of historical data")]
    public DateTime DeltaReadingStartDate { get; set; }
    [DemandsInitialization("How many days the procedural fetching should look back ")]
    public int DeltaReadingLookBackDays { get; set; } = 0;
    [DemandsInitialization("How many days the procedural fetching should look forward ")]
    public int DeltaReadingLookForwardDays { get; set; } = 0;

    [DemandsInitialization("If you only want to progress the procedural load to the most recent date seen in the procedural load, not the date + X days, then tick this box")]
    public bool SetDeltaReadingToLatestSeenDatePostLoad { get; set; } = false;

    [DemandsInitialization("Internal Value")]
    public DateTime? MostRecentlySeenDate { get; set; }



    private static string GetCorrectDateAddForDatabaseType(DatabaseType dbType, string addType, string amount)
    {
        switch (dbType)
        {
            case DatabaseType.PostgreSql:
                return $"cast((NOW() AT TIME ZONE 'UTC' + interval '{amount} {addType}S') as Date)";
            case DatabaseType.Oracle:
                if (addType == "DAY") return $"TRUNC(SYS_EXTRACT_UTC(SYSTIMESTAMP) + INTERVAL '{amount}' DAY)";
                if (addType == "WEEK") return $"TRUNC(SYS_EXTRACT_UTC(SYSTIMESTAMP) + INTERVAL '{int.Parse(amount) * 7}' DAY)";
                if (addType == "MONTH") return $"TRUNC(ADD_MONTHS(SYS_EXTRACT_UTC(SYSTIMESTAMP), {amount}))";
                if (addType == "YEAR") return $"TRUNC(ADD_MONTHS(SYS_EXTRACT_UTC(SYSTIMESTAMP), {int.Parse(amount) * 12}))";
                return $"TRUNC(SYS_EXTRACT_UTC(SYSTIMESTAMP) + INTERVAL '{amount}' DAY)";
            case DatabaseType.MicrosoftSQLServer:
                return $"CAST(DATEADD({addType}, {amount}, GETUTCDATE()) as Date)";
            case DatabaseType.MySql:
                return $"DATE(DATE_ADD(UTC_TIMESTAMP(), INTERVAL {amount} {addType}))";
            default:
                throw new InvalidOperationException("Unknown Database Type");
        }
    }

    private string ConvertDateString(DatabaseType dbType, string dateString)
    {
        switch (dbType)
        {
            case DatabaseType.PostgreSql:
                return $"'{dateString}'";
            case DatabaseType.Oracle:
                return $"TO_TIMESTAMP('{dateString}', 'YYYY-MM-DD HH24:MI:SS.FF3')";
            case DatabaseType.MicrosoftSQLServer:
                return $"convert(Date,'{dateString}')";
            case DatabaseType.MySql:
                return $"convert('{dateString}',Date)";
            default:
                return $"convert(Date,'{dateString}')";
        }

    }

    private static readonly Regex BareIdentifier = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    /// <summary>
    /// Returns the SQL with which to refer to the configured date <paramref name="column"/> of <paramref name="table"/>.
    /// See <see cref="ResolveColumnSql"/>.
    /// </summary>
    protected static string GetColumnSql(DiscoveredTable table, string column)
    {
        if (table == null || string.IsNullOrWhiteSpace(column) || !BareIdentifier.IsMatch(column) || !table.Exists())
            return column;

        return ResolveColumnSql(table.GetQuerySyntaxHelper(), column,
            table.DiscoverColumns().Select(static c => c.GetRuntimeName()).ToArray());
    }

    /// <summary>
    /// Matches a bare <paramref name="column"/> name (letters, digits and underscores) against the names of the
    /// <paramref name="tableColumns"/>, exact case first and then ignoring case, and returns the real name wrapped by
    /// <paramref name="syntax"/>. Unquoted names are folded by some DBMS (PostgreSQL to lower case, Oracle to upper
    /// case), so a column created with a quoted mixed-case name (as FAnsi does) is otherwise unreachable, while a
    /// conventional name typed in another case keeps resolving. Anything else (already wrapped or qualified names,
    /// expressions such as casts) and names matching no column, or several, are returned unchanged.
    /// </summary>
    public static string ResolveColumnSql(IQuerySyntaxHelper syntax, string column,
        IReadOnlyCollection<string> tableColumns)
    {
        if (string.IsNullOrWhiteSpace(column) || !BareIdentifier.IsMatch(column))
            return column;

        var match = SingleOrNull(tableColumns.Where(c => c.Equals(column, StringComparison.Ordinal))) ??
                    SingleOrNull(tableColumns.Where(c => c.Equals(column, StringComparison.OrdinalIgnoreCase)));

        return match == null ? column : syntax.EnsureWrapped(match);
    }

    private static string SingleOrNull(IEnumerable<string> candidates)
    {
        var found = candidates.Take(2).ToArray();
        return found.Length == 1 ? found[0] : null;
    }

    /// <summary>
    /// Returns the WHERE clause (with leading space) that restricts the fetch to <see cref="HistoricalFetchDuration"/>.
    /// <paramref name="column"/> is inserted as SQL; use <see cref="GetColumnSql"/> to refer to a column by name.
    /// </summary>
    public string SqlHistoricalDataFilter(ILoadMetadata loadMetadata, DatabaseType dbType, string column)
    {
        // Don't cast to Date - preserve time component for accurate filtering
        // Casting to Date causes timezone-sensitive failures when time crosses midnight

        switch (HistoricalFetchDuration)
        {
            case AttacherHistoricalDurations.Past24Hours:
                return $" WHERE {column} > {GetCorrectDateAddForDatabaseType(dbType, "DAY", "-1")}";
            case AttacherHistoricalDurations.Past7Days:
                return $" WHERE {column} > {GetCorrectDateAddForDatabaseType(dbType, "WEEK", "-1")}";
            case AttacherHistoricalDurations.PastMonth:
                return $" WHERE {column} > {GetCorrectDateAddForDatabaseType(dbType, "MONTH", "-1")}";
            case AttacherHistoricalDurations.PastYear:
                return $" WHERE {column} > {GetCorrectDateAddForDatabaseType(dbType, "YEAR", "-1")}";
            case AttacherHistoricalDurations.SinceLastUse:
                return loadMetadata.LastLoadTime is not null ? $" WHERE {column} > {ConvertDateString(dbType, loadMetadata.LastLoadTime.GetValueOrDefault().ToString(RemoteTableDateFormat))}" : "";
            case AttacherHistoricalDurations.Custom:
                if (CustomFetchDurationStartDate == DateTime.MinValue && CustomFetchDurationEndDate != DateTime.MinValue)
                {
                    //end only
                    return $" WHERE {column} <= {ConvertDateString(dbType, CustomFetchDurationEndDate.ToString(RemoteTableDateFormat))}";
                }

                if (CustomFetchDurationStartDate != DateTime.MinValue && CustomFetchDurationEndDate == DateTime.MinValue)
                {
                    //start only
                    return $" WHERE {column} >= {ConvertDateString(dbType, CustomFetchDurationStartDate.ToString(RemoteTableDateFormat))}";
                }

                if (CustomFetchDurationStartDate == DateTime.MinValue && CustomFetchDurationEndDate == DateTime.MinValue)
                {
                    //No Dates
                    return "";
                }

                return $" WHERE {column} >= {ConvertDateString(dbType, CustomFetchDurationStartDate.ToString(RemoteTableDateFormat))} AND {column} <= {ConvertDateString(dbType, CustomFetchDurationEndDate.ToString(RemoteTableDateFormat))}";
            case AttacherHistoricalDurations.DeltaReading:
                if (DeltaReadingStartDate == DateTime.MinValue) return "";
                var startDate = DeltaReadingStartDate.AddDays(-DeltaReadingLookBackDays);
                var endDate = DeltaReadingStartDate.AddDays(DeltaReadingLookForwardDays);
                return $" WHERE {column} >= {ConvertDateString(dbType, startDate.ToString(RemoteTableDateFormat))} AND {column} < {ConvertDateString(dbType, endDate.ToString(RemoteTableDateFormat))}";
            default:
                return "";
        }
    }



    private bool IsThisRemoteAttacher(IProcessTask task)
    {
        if (task.ProcessTaskType != ProcessTaskType.Attacher) return false;
        try
        {
            if (HistoricalFetchDuration.ToString() != task.ProcessTaskArguments.First(static arg => arg.Name == "HistoricalFetchDuration").Value) return false;
            if (RemoteTableDateColumn.ToString() != task.ProcessTaskArguments.First(static arg => arg.Name == "RemoteTableDateColumn").Value) return false;

            if (CustomFetchDurationStartDate == DateTime.MinValue && task.ProcessTaskArguments.First(static arg => arg.Name == "CustomFetchDurationStartDate").Value != null) return false;
            if (CustomFetchDurationStartDate != DateTime.MinValue && task.ProcessTaskArguments.First(static arg => arg.Name == "CustomFetchDurationStartDate").Value == null) return false;
            if (CustomFetchDurationStartDate != DateTime.MinValue && DateTime.Parse(task.ProcessTaskArguments.First(static arg => arg.Name == "CustomFetchDurationStartDate").Value) != CustomFetchDurationStartDate) return false;

            if (CustomFetchDurationEndDate == DateTime.MinValue && task.ProcessTaskArguments.First(static arg => arg.Name == "CustomFetchDurationStartDate").Value != null) return false;
            if (CustomFetchDurationEndDate != DateTime.MinValue && task.ProcessTaskArguments.First(static arg => arg.Name == "CustomFetchDurationEndDate").Value == null) return false;
            if (CustomFetchDurationEndDate != DateTime.MinValue && DateTime.Parse(task.ProcessTaskArguments.First(static arg => arg.Name == "CustomFetchDurationEndDate").Value) != CustomFetchDurationEndDate) return false;

            if (DeltaReadingStartDate == DateTime.MinValue && task.ProcessTaskArguments.First(static arg => arg.Name == "DeltaReadingStartDate").Value != null) return false;
            if (DeltaReadingStartDate != DateTime.MinValue && task.ProcessTaskArguments.First(static arg => arg.Name == "DeltaReadingStartDate").Value == null) return false;
            if (DeltaReadingStartDate != DateTime.MinValue && DateTime.Parse(task.ProcessTaskArguments.First(static arg => arg.Name == "DeltaReadingStartDate").Value) != DeltaReadingStartDate) return false;

            if (DeltaReadingLookBackDays.ToString() != task.ProcessTaskArguments.First(static arg => arg.Name == "DeltaReadingLookBackDays").Value) return false;
            if (DeltaReadingLookForwardDays.ToString() != task.ProcessTaskArguments.First(static arg => arg.Name == "DeltaReadingLookForwardDays").Value) return false;
            if (SetDeltaReadingToLatestSeenDatePostLoad.ToString() != task.ProcessTaskArguments.First(static arg => arg.Name == "SetDeltaReadingToLatestSeenDatePostLoad").Value) return false;
        }
        catch (Exception)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Records the latest date in the loaded (RAW) copy of <paramref name="table"/> as <see cref="MostRecentlySeenDate"/>.
    /// The query runs on the RAW server, so it is built with that server's syntax whatever DBMS the data came from.
    /// </summary>
    public void FindMostRecentDateInLoadedData(string table, IDataLoadJob job, bool userOverrideColumn = false)
    {
        var column = RemoteTableDateColumn;
        if (userOverrideColumn && !string.IsNullOrWhiteSpace(RawTableDateColumn))
        {
            column = RawTableDateColumn;
        }

        // The table is qualified with the database, because not every connection has a default one: Oracle's is the
        // user logged in as, so an unqualified table name there is looked for in that user's own schema
        var rawTable = _dbInfo.ExpectTable(table);
        column = GetColumnSql(rawTable, column);
        var maxDateSql = $"SELECT MAX({column}) FROM {rawTable.GetFullyQualifiedName()} {SqlHistoricalDataFilter(job.LoadMetadata, _dbInfo.Server.DatabaseType, column)}";

        using var con = _dbInfo.Server.GetConnection();
        using var dt = new DataTable();
        using var cmd = _dbInfo.Server.GetCommand(maxDateSql, con);
        cmd.CommandTimeout = 30000;
        using var da = _dbInfo.Server.GetDataAdapter(cmd);
        da.Fill(dt);
        MostRecentlySeenDate = dt.Rows.Count > 0 && dt.Rows[0].ItemArray[0].ToString() != "" ? DateTime.Parse(dt.Rows[0].ItemArray[0].ToString()) : null;
        foreach (var task in job.LoadMetadata.ProcessTasks.Where(IsThisRemoteAttacher).OfType<ProcessTask>())
        {
            task.SetArgumentValue("MostRecentlySeenDate", MostRecentlySeenDate);
            task.SaveToDatabase();
        }
    }

    public override ExitCodeType Attach(IDataLoadJob job, GracefulCancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    public override void Check(ICheckNotifier notifier)
    {
        throw new NotImplementedException();
    }

    public override void LoadCompletedSoDispose(ExitCodeType exitCode, IDataLoadEventListener postLoadEventListener)
    {
    }
}
