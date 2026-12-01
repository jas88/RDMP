// Copyright (c) The University of Dundee 2018-2019
// This file is part of the Research Data Management Platform (RDMP).
// RDMP is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.
// RDMP is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
// You should have received a copy of the GNU General Public License along with RDMP. If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using FAnsi.Discovery;
using FAnsi.Discovery.QuerySyntax;
using Oracle.ManagedDataAccess.Client;
using Rdmp.Core.DataLoad.Triggers.Exceptions;
using Rdmp.Core.ReusableLibraryCode.Checks;
using Rdmp.Core.ReusableLibraryCode.Exceptions;
using Rdmp.Core.ReusableLibraryCode.Settings;

namespace Rdmp.Core.DataLoad.Triggers.Implementations;

/// <inheritdoc/>
internal class OracleTriggerImplementer : MySqlTriggerImplementer
{
    /// <inheritdoc cref="TriggerImplementer(DiscoveredTable,bool)"/>
    public OracleTriggerImplementer(DiscoveredTable table, bool createDataLoadRunIDAlso = true) : base(table,
        createDataLoadRunIDAlso)
    {
    }

    public override string CreateTrigger(ICheckNotifier notifier)
    {
        var creationSql = base.CreateTrigger(notifier);

        var owner = GetTableOwner();
        var name = GetTriggerRuntimeName();

        // The trigger is created in the schema of the table, not of the user logged in as. A trigger runs with the
        // rights its owner holds directly (those held through a role such as DBA do not count), so one owned by
        // another user could only write to the archive table if that user had been granted INSERT on it by name.
        // The body is a PL/SQL block, which must end with a semicolon.
        // Get either wrong and Oracle still creates the trigger, but with a compilation error, and every UPDATE of
        // the table then fails with ORA-04098
        var sql = $@"CREATE OR REPLACE TRIGGER {Qualify(owner, name)}
BEFORE UPDATE ON {_table.GetFullyQualifiedName()}
FOR EACH ROW
{CreateTriggerBody()};";

        using var con = _server.GetConnection();
        con.Open();

        ExecuteNonQuery(sql, con);

        ThrowIfTriggerDidNotCompile(con, owner, name, sql);

        // RDMP used to create the trigger in the schema of the user logged in as. One left there was not replaced by
        // the statement above, and the table would have two triggers, both writing to the archive. It is only
        // dropped now that the new trigger is known to compile, so that a failure does not take a working one away
        foreach (var otherOwner in GetTriggerOwners(con).Where(o => !o.Equals(owner, StringComparison.Ordinal)))
            ExecuteNonQuery($"DROP TRIGGER {Qualify(otherOwner, name)}", con);

        return creationSql;
    }

    public override void DropTrigger(out string problemsDroppingTrigger, out string thingsThatWorkedDroppingTrigger)
    {
        problemsDroppingTrigger = "";
        thingsThatWorkedDroppingTrigger = "";

        try
        {
            using var con = _server.GetConnection();
            con.Open();

            var name = GetTriggerRuntimeName();
            var owners = GetTriggerOwners(con);

            if (owners.Count == 0)
            {
                problemsDroppingTrigger +=
                    $"Failed to drop Trigger:{name} does not exist on {_table.GetFullyQualifiedName()}{Environment.NewLine}";
                return;
            }

            // set after every drop, so that the triggers already dropped are still reported if a later drop fails
            var dropped = new List<string>();
            foreach (var owner in owners)
            {
                ExecuteNonQuery($"DROP TRIGGER {Qualify(owner, name)}", con);
                dropped.Add($"Dropped trigger {Qualify(owner, name)}");
                thingsThatWorkedDroppingTrigger = string.Join(Environment.NewLine, dropped);
            }
        }
        catch (Exception exception)
        {
            //this is not a problem really since it is likely that DLE chose to recreate the trigger because it was FUBARed or missing, this is just belt and braces try and drop anything that is lingering, whether or not it is there
            problemsDroppingTrigger += $"Failed to drop Trigger:{exception.Message}{Environment.NewLine}";
        }
    }

    protected override string GetTriggerName()
    {
        // Oracle has a 30-character identifier limit for trigger names
        var tableName = QuerySyntaxHelper.MakeHeaderNameSensible(_table.GetRuntimeName());
        var triggerName = $"{tableName}_ONUPDATE";

        // Truncate to 30 characters if needed (Oracle limit)
        if (triggerName.Length > 30)
            triggerName = triggerName.Substring(0, 30);

        return triggerName;
    }

    /// <summary>
    /// The name of the trigger as Oracle's data dictionary holds it
    /// </summary>
    private string GetTriggerRuntimeName() => GetTriggerName().ToUpperInvariant();

    /// <summary>
    /// The schema (user) which owns the table: what FAnsi calls its database
    /// </summary>
    private string GetTableOwner() => _table.Database.GetRuntimeName();

    private static string Qualify(string owner, string name) => $"\"{owner}\".\"{name}\"";

    private void ExecuteNonQuery(string sql, DbConnection con)
    {
        using var cmd = _server.GetCommand(sql, con);
        cmd.CommandTimeout = UserSettings.ArchiveTriggerTimeout;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Returns a query for <paramref name="select"/> from all_triggers (as t), for the triggers of the expected name
    /// on the table. A trigger name is only unique within its owner's schema, so the name alone could find the
    /// trigger of a table of the same name in another schema. The owner of the trigger is deliberately not part of
    /// the search: see <see cref="CreateTrigger"/>.
    /// </summary>
    private DbCommand GetTriggerQuery(string select, DbConnection con, string andWhere = "")
    {
        // Parameters are bound by position, so they are added in the order the query uses them
        var cmd = _server.GetCommand(
            $"{select} from all_triggers t where t.trigger_name = :triggerName and t.table_owner = :tableOwner and t.table_name = :tableName{andWhere}",
            con);
        cmd.CommandTimeout = UserSettings.ArchiveTriggerTimeout;
        _server.AddParameterWithValueToCommand(":triggerName", cmd, GetTriggerRuntimeName());
        _server.AddParameterWithValueToCommand(":tableOwner", cmd, GetTableOwner());
        _server.AddParameterWithValueToCommand(":tableName", cmd, _table.GetRuntimeName());
        return cmd;
    }

    private List<string> GetTriggerOwners(DbConnection con)
    {
        var owners = new List<string>();

        using var cmd = GetTriggerQuery("select t.owner", con);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            owners.Add(r.GetValue(0).ToString());

        return owners;
    }

    /// <summary>
    /// Oracle creates a trigger whose body does not compile without reporting an error, and the trigger then fails
    /// every UPDATE of its table with ORA-04098, which does not say what is wrong with it. This asks for the
    /// compilation errors straight after creating the trigger and throws if there are any.
    /// </summary>
    private void ThrowIfTriggerDidNotCompile(DbConnection con, string owner, string name, string sql)
    {
        var invalid = false;
        var errors = new List<string>();

        // Parameters are bound by position, so they are added in the order the query uses them
        using (var cmd = _server.GetCommand(
                   @"select o.status, e.line, e.position, e.text
from all_objects o
left join all_errors e on e.owner = o.owner and e.name = o.object_name and e.type = o.object_type and e.attribute = 'ERROR'
where o.owner = :triggerOwner and o.object_name = :triggerName and o.object_type = 'TRIGGER'
order by e.sequence", con))
        {
            cmd.CommandTimeout = UserSettings.ArchiveTriggerTimeout;
            _server.AddParameterWithValueToCommand(":triggerOwner", cmd, owner);
            _server.AddParameterWithValueToCommand(":triggerName", cmd, name);

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                invalid |= "INVALID".Equals(r.GetValue(0).ToString(), StringComparison.OrdinalIgnoreCase);

                if (!r.IsDBNull(3))
                    errors.Add($"line {r.GetValue(1)}, position {r.GetValue(2)}: {r.GetValue(3).ToString()?.Trim()}");
            }
        }

        if (!invalid && errors.Count == 0)
            return;

        var problem = errors.Count == 0
            ? "Oracle marked it invalid but lists no compilation errors for it in ALL_ERRORS"
            : string.Join(Environment.NewLine, errors);

        throw new TriggerException(
            $"Trigger {Qualify(owner, name)} on {_table.GetFullyQualifiedName()} was created but did not compile, so every UPDATE of the table will fail (ORA-04098) until it is recreated or dropped:{Environment.NewLine}{problem}{Environment.NewLine}The SQL of the trigger was:{Environment.NewLine}{sql}");
    }

    public override TriggerStatus GetTriggerStatus()
    {
        try
        {
            using var con = _server.GetConnection();
            con.Open();

            // A trigger which did not compile is still listed as enabled, but cannot run. One which Oracle has only
            // marked invalid (e.g. because its table has since been altered) is recompiled when it next fires, and
            // has no errors listed until that fails, so that alone is not treated as broken
            using var cmd = GetTriggerQuery(
                "select t.status, (select count(*) from all_errors e where e.owner = t.owner and e.name = t.trigger_name and e.type = 'TRIGGER' and e.attribute = 'ERROR')",
                con);
            using var r = cmd.ExecuteReader();

            var found = false;
            while (r.Read())
            {
                found = true;

                // Treat broken triggers as disabled
                if (!"ENABLED".Equals(r.GetValue(0).ToString(), StringComparison.Ordinal) ||
                    Convert.ToInt32(r.GetValue(1), CultureInfo.InvariantCulture) > 0)
                    return TriggerStatus.Disabled;
            }

            return found ? TriggerStatus.Enabled : TriggerStatus.Missing;
        }
        catch (Exception)
        {
            // If we can't query the trigger status, assume it's missing/broken
            return TriggerStatus.Missing;
        }
    }

    protected override string GetTriggerBody()
    {
        try
        {
            using var con = _server.GetConnection();
            con.Open();

            using var cmd = GetTriggerQuery("select t.trigger_body", con, " and t.status = 'ENABLED'");
            ((OracleCommand)cmd).InitialLONGFetchSize = -1;
            using var r = cmd.ExecuteReader();

            while (r.Read())
                return (string)r["trigger_body"];
        }
        catch (Exception)
        {
            // If there's an error (e.g., trigger is invalid), return null to indicate it needs recreation
            return null;
        }

        return null;
    }

    protected override void AddValidFrom(DiscoveredTable table, IQuerySyntaxHelper syntaxHelper)
    {
        _table.AddColumn(SpecialFieldNames.ValidFrom, " DATE DEFAULT CURRENT_TIMESTAMP", true,
            UserSettings.ArchiveTriggerTimeout);
    }

    protected override string CreateTriggerBody()
    {
        var syntax = _table.GetQuerySyntaxHelper();

        return $@"BEGIN
    INSERT INTO {_archiveTable.GetFullyQualifiedName()} ({string.Join(",", _columns.Select(c => syntax.EnsureWrapped(c.GetRuntimeName())))},hic_validTo,hic_userID,hic_status) VALUES ({string.Join(",", _columns.Select(c => $":old.{syntax.EnsureWrapped(c.GetRuntimeName())}"))},CURRENT_DATE,USER,'U');

  :new.{syntax.EnsureWrapped(SpecialFieldNames.ValidFrom)} := sysdate;


  END";
    }

    protected override void AssertTriggerBodiesAreEqual(string sqlThen, string sqlNow)
    {
        sqlNow ??= "";
        sqlThen ??= "";

        if (!sqlNow.Trim(';', ' ', '\t').Equals(sqlThen.Trim(';', ' ', '\t')))
            throw new ExpectedIdenticalStringsException("Sql body for trigger doesn't match expected sql", sqlThen,
                sqlNow);
    }
}