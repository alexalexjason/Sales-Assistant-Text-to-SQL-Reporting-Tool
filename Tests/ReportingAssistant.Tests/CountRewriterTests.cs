using ReportingAssistant.Services;

namespace ReportingAssistant.Tests;

public class CountRewriterTests
{
    private readonly AssistantOptions _options = AppSettings.LoadAssistantOptions();
    private readonly CountRewriter _rewriter;
    private readonly SqlValidator _validator;

    public CountRewriterTests()
    {
        var monitor = new FixedOptionsMonitor<AssistantOptions>(_options);
        _rewriter = new CountRewriter(monitor);
        _validator = new SqlValidator(monitor);
    }

    [Theory]
    [InlineData(
        "SELECT COUNT(*) AS TotalOrders FROM Sales.SalesOrderHeader",
        "SELECT COUNT(SalesOrderID) AS TotalOrders FROM Sales.SalesOrderHeader")]
    [InlineData(
        "SELECT COUNT(*) AS TotalOrders\nFROM Sales.SalesOrderHeader",
        "SELECT COUNT(SalesOrderID) AS TotalOrders\nFROM Sales.SalesOrderHeader")]
    [InlineData(
        "SELECT COUNT(*) AS Stores FROM Sales.Store AS s",
        "SELECT COUNT(s.BusinessEntityID) AS Stores FROM Sales.Store AS s")]
    [InlineData(
        "SELECT COUNT(*) AS Stores FROM Sales.Store AS [my store]",
        "SELECT COUNT([my store].BusinessEntityID) AS Stores FROM Sales.Store AS [my store]")]
    [InlineData(
        "SELECT COUNT(1) AS People FROM Person.Person",
        "SELECT COUNT(BusinessEntityID) AS People FROM Person.Person")]
    [InlineData(
        "SELECT COUNT_BIG(*) AS Addresses FROM Person.Address",
        "SELECT COUNT_BIG(AddressID) AS Addresses FROM Person.Address")]
    [InlineData(
        "select count(*) from sales.salesperson",
        "select count(BusinessEntityID) from sales.salesperson")]
    [InlineData(
        "SELECT OnlineOrderFlag, COUNT(*) AS Orders FROM Sales.SalesOrderHeader GROUP BY OnlineOrderFlag",
        "SELECT OnlineOrderFlag, COUNT(SalesOrderID) AS Orders FROM Sales.SalesOrderHeader GROUP BY OnlineOrderFlag")]
    [InlineData(
        "SELECT (SELECT COUNT(*) FROM Sales.SalesPerson) AS SalesPeople, (SELECT COUNT(*) FROM Sales.Store) AS Stores",
        "SELECT (SELECT COUNT(BusinessEntityID) FROM Sales.SalesPerson) AS SalesPeople, (SELECT COUNT(BusinessEntityID) FROM Sales.Store) AS Stores")]
    public void Counts_the_key_column_on_a_single_table_with_hidden_columns(string sql, string expected)
    {
        var changed = _rewriter.TryRewrite(sql, out var rewritten);

        Assert.True(changed);
        Assert.Equal(expected, rewritten);
        Assert.True(_validator.Validate(rewritten).IsValid, _validator.Validate(rewritten).Error);
    }

    [Theory]
    [InlineData("SELECT COUNT(*) AS Customers FROM Sales.Customer")]
    [InlineData("SELECT COUNT(*) AS Orders FROM Sales.SalesOrderHeader AS h JOIN Sales.Customer AS c ON c.CustomerID = h.CustomerID")]
    [InlineData("SELECT COUNT(SalesOrderID) AS Orders FROM Sales.SalesOrderHeader")]
    [InlineData("SELECT COUNT(DISTINCT CustomerID) AS Customers FROM Sales.SalesOrderHeader")]
    [InlineData("SELECT COUNT(NULL) AS Nothing FROM Sales.SalesOrderHeader")]
    [InlineData("SELECT COUNT(*) AS Orders FROM (SELECT SalesOrderID FROM Sales.SalesOrderHeader) AS x")]
    [InlineData("SELEC COUNT(*) FROM Sales.SalesOrderHeader")]
    [InlineData("")]
    public void Leaves_other_queries_unchanged(string sql)
    {
        var changed = _rewriter.TryRewrite(sql, out var rewritten);

        Assert.False(changed);
        Assert.Equal(sql, rewritten);
    }

    [Fact]
    public void Every_table_with_hidden_columns_has_a_count_column()
    {
        var tablesWithHiddenColumns = _options.HiddenColumns
            .Select(c => c[..c.LastIndexOf('.')])
            .Distinct(StringComparer.OrdinalIgnoreCase);

        Assert.All(tablesWithHiddenColumns, table => Assert.Contains(table, _options.CountColumns.Keys, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void No_count_column_is_itself_hidden()
    {
        Assert.All(_options.CountColumns, pair =>
            Assert.DoesNotContain($"{pair.Key}.{pair.Value}", _options.HiddenColumns, StringComparer.OrdinalIgnoreCase));
    }
}
