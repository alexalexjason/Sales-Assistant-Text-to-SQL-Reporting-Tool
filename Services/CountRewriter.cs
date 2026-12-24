using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace ReportingAssistant.Services;

public sealed class CountRewriter
{
    private static readonly Regex PlainIdentifier = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    private readonly IOptionsMonitor<AssistantOptions> _options;

    public CountRewriter(IOptionsMonitor<AssistantOptions> options)
    {
        _options = options;
    }

    public bool TryRewrite(string? sql, out string rewritten)
    {
        rewritten = sql ?? "";
        var countColumns = new Dictionary<string, string>(_options.CurrentValue.CountColumns, StringComparer.OrdinalIgnoreCase);
        if (countColumns.Count == 0 || string.IsNullOrWhiteSpace(sql))
        {
            return false;
        }

        TSqlFragment fragment;
        IList<ParseError> errors;
        using (var reader = new StringReader(sql))
        {
            fragment = new TSql160Parser(true).Parse(reader, out errors);
        }
        if (errors.Count > 0)
        {
            return false;
        }

        var specs = new QuerySpecificationCollector();
        fragment.Accept(specs);

        var edits = new List<(int Start, int Length, string Text)>();
        foreach (var spec in specs.Found)
        {
            if (spec.FromClause?.TableReferences is not { Count: 1 } sources
                || sources[0] is not NamedTableReference table
                || table.SchemaObject.SchemaIdentifier is null
                || table.SchemaObject.DatabaseIdentifier is not null
                || table.SchemaObject.ServerIdentifier is not null
                || !countColumns.TryGetValue($"{table.SchemaObject.SchemaIdentifier.Value}.{table.SchemaObject.BaseIdentifier.Value}", out var keyColumn))
            {
                continue;
            }

            var column = table.Alias is null ? keyColumn : $"{Quote(table.Alias.Value)}.{keyColumn}";
            var counts = new CountCallFinder(spec);
            spec.Accept(counts);
            foreach (var argument in counts.Arguments)
            {
                edits.Add((argument.StartOffset, argument.FragmentLength, column));
            }
        }

        if (edits.Count == 0)
        {
            return false;
        }

        var text = new StringBuilder(sql);
        foreach (var (start, length, replacement) in edits.OrderByDescending(e => e.Start))
        {
            text.Remove(start, length).Insert(start, replacement);
        }
        rewritten = text.ToString();
        return true;
    }

    private static string Quote(string identifier) =>
        PlainIdentifier.IsMatch(identifier) ? identifier : "[" + identifier.Replace("]", "]]") + "]";

    private sealed class QuerySpecificationCollector : TSqlFragmentVisitor
    {
        public List<QuerySpecification> Found { get; } = new();

        public override void Visit(QuerySpecification node) => Found.Add(node);
    }

    private sealed class CountCallFinder : TSqlFragmentVisitor
    {
        private readonly QuerySpecification _scope;

        public CountCallFinder(QuerySpecification scope)
        {
            _scope = scope;
        }

        public List<ScalarExpression> Arguments { get; } = new();

        public override void ExplicitVisit(QuerySpecification node)
        {
            if (ReferenceEquals(node, _scope))
            {
                base.ExplicitVisit(node);
            }
        }

        public override void Visit(FunctionCall node)
        {
            var name = node.FunctionName?.Value;
            var isCount = string.Equals(name, "COUNT", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(name, "COUNT_BIG", StringComparison.OrdinalIgnoreCase);
            if (isCount
                && node.CallTarget is null
                && node.UniqueRowFilter != UniqueRowFilter.Distinct
                && node.Parameters.Count == 1
                && node.Parameters[0] is ColumnReferenceExpression { ColumnType: ColumnType.Wildcard } or (Literal and not NullLiteral))
            {
                Arguments.Add(node.Parameters[0]);
            }
        }
    }
}
