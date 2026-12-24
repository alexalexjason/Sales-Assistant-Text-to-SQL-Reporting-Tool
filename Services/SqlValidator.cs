using Microsoft.Extensions.Options;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace ReportingAssistant.Services;

public sealed record ValidationResult(bool IsValid, string? Error, List<string> Tables)
{
    public static ValidationResult Fail(string error) => new(false, error, new List<string>());
}

/// <summary>
/// Checks generated SQL before it runs, using Microsoft's T-SQL parser (not text matching):
/// exactly one statement, a SELECT (WITH ... SELECT is fine) that creates nothing,
/// and every table it reads is on the allowed list. This is the second safety layer;
/// the read-only database login is the third.
/// </summary>
public sealed class SqlValidator
{
    // Kinds of FROM-clause sources a plain reporting query needs. Anything else is refused,
    // including OPENROWSET/OPENQUERY, table-valued functions, table variables and full-text functions.
    private static readonly HashSet<string> AllowedSourceKinds = new(StringComparer.Ordinal)
    {
        "NamedTableReference",
        "QueryDerivedTable",
        "InlineDerivedTable",
        "QualifiedJoin",
        "UnqualifiedJoin",
        "JoinParenthesisTableReference",
        "PivotedTableReference",
        "UnpivotedTableReference"
    };

    private readonly IOptionsMonitor<AssistantOptions> _options;

    public SqlValidator(IOptionsMonitor<AssistantOptions> options)
    {
        _options = options;
    }

    public ValidationResult Validate(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return ValidationResult.Fail("The query is empty.");
        }

        var parser = new TSql160Parser(true);
        TSqlFragment fragment;
        IList<ParseError> errors;
        using (var reader = new StringReader(sql))
        {
            fragment = parser.Parse(reader, out errors);
        }

        if (errors.Count > 0)
        {
            var first = errors[0];
            return ValidationResult.Fail($"The query isn't valid T-SQL (line {first.Line}): {first.Message}");
        }
        if (fragment is not TSqlScript script)
        {
            return ValidationResult.Fail("The query couldn't be read.");
        }

        var statements = script.Batches.SelectMany(b => b.Statements).ToList();
        if (statements.Count == 0)
        {
            return ValidationResult.Fail("The query is empty.");
        }
        if (script.Batches.Count != 1 || statements.Count != 1)
        {
            return ValidationResult.Fail($"Only one statement is allowed; this has {statements.Count}.");
        }
        if (statements[0] is not SelectStatement select)
        {
            return ValidationResult.Fail($"Only SELECT queries are allowed; this is a {Describe(statements[0])}.");
        }
        if (select.Into is not null)
        {
            return ValidationResult.Fail("SELECT ... INTO creates a table, so it isn't allowed.");
        }

        var cteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (select.WithCtesAndXmlNamespaces?.CommonTableExpressions is { } ctes)
        {
            foreach (var cte in ctes)
            {
                cteNames.Add(cte.ExpressionName.Value);
            }
        }

        var allowedTables = new HashSet<string>(_options.CurrentValue.AllowedTables, StringComparer.OrdinalIgnoreCase);
        var visitor = new SourceVisitor(allowedTables, cteNames);
        select.Accept(visitor);

        if (visitor.Problems.Count > 0)
        {
            return ValidationResult.Fail(visitor.Problems[0]);
        }
        if (visitor.Tables.Count == 0)
        {
            return ValidationResult.Fail("The query doesn't read from any of the allowed tables.");
        }
        return new ValidationResult(true, null, visitor.Tables.ToList());
    }

    private static string Describe(TSqlStatement statement)
    {
        var name = statement.GetType().Name;
        if (name.EndsWith("Statement", StringComparison.Ordinal)) name = name[..^"Statement".Length];
        return name.ToUpperInvariant() + " statement";
    }

    private sealed class SourceVisitor : TSqlFragmentVisitor
    {
        private readonly HashSet<string> _allowedTables;
        private readonly HashSet<string> _cteNames;

        public SourceVisitor(HashSet<string> allowedTables, HashSet<string> cteNames)
        {
            _allowedTables = allowedTables;
            _cteNames = cteNames;
        }

        public List<string> Problems { get; } = new();
        public SortedSet<string> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);

        // Called for every data source in a FROM clause, whatever its kind.
        public override void Visit(TableReference node)
        {
            var kind = node.GetType().Name;
            if (!AllowedSourceKinds.Contains(kind))
            {
                Problems.Add($"This kind of data source isn't allowed ({kind}). Queries may only read the allowed tables.");
            }
        }

        public override void Visit(NamedTableReference node)
        {
            var name = node.SchemaObject;
            if (name.ServerIdentifier is not null || name.DatabaseIdentifier is not null)
            {
                Problems.Add("Queries may not reach into other databases or servers.");
                return;
            }

            var table = name.BaseIdentifier?.Value ?? "";
            var schema = name.SchemaIdentifier?.Value;
            if (schema is null)
            {
                if (!_cteNames.Contains(table))
                {
                    Problems.Add($"Table \"{table}\" must be written with its schema, for example Sales.SalesOrderHeader.");
                }
                return;
            }

            var fullName = $"{schema}.{table}";
            if (_allowedTables.Contains(fullName))
            {
                Tables.Add(fullName);
            }
            else
            {
                Problems.Add($"{fullName} isn't one of the tables this assistant may read.");
            }
        }

        public override void Visit(GlobalVariableExpression node)
        {
            Problems.Add("System variables such as @@VERSION aren't allowed.");
        }
    }
}
