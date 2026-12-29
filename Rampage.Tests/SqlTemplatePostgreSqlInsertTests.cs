using Rampage.Data;
using Rampage.Data.Client;
using Xunit;

namespace Rampage.Tests;

public sealed class SqlTemplatePostgreSqlInsertTests
{
    private sealed class TestPgSqlTemplate() : SqlTemplate(DatabaseType.PostgreSQL);

    [TableMapping("article_tag")]
    private sealed class AutoIncrementRow
    {
        [FieldMapping(PrimaryKey = true, ColumnName = "id", AutoIncrement = true)]
        public int Id { get; set; }

        [FieldMapping(ColumnName = "article_id")]
        public string ArticleId { get; set; } = string.Empty;

        [FieldMapping(ColumnName = "tag_id")]
        public string TagId { get; set; } = string.Empty;
    }

    [Fact]
    public void SingleInsertWithoutExplicitIdUsesReturningWithoutSetval()
    {
        SqlTemplate template = new TestPgSqlTemplate();
        SqlInfo sqlInfo = template.BuildSqlOfInsert(new AutoIncrementRow { ArticleId = "a1", TagId = "t1" }, insertId: false);

        Assert.True(sqlInfo.IsAutoIncrement);
        Assert.Contains("RETURNING \"id\";", sqlInfo.Sql);
        Assert.DoesNotContain("setval(", sqlInfo.Sql);
    }

    [Fact]
    public void SingleInsertWithExplicitIdSeparatesStatementAndMarksSequenceCalledWhenNonEmpty()
    {
        SqlTemplate template = new TestPgSqlTemplate();
        SqlInfo sqlInfo = template.BuildSqlOfInsert(new AutoIncrementRow { Id = 148, ArticleId = "a1", TagId = "t1" }, insertId: true);

        Assert.False(sqlInfo.IsAutoIncrement);
        Assert.Contains("VALUES (@Id,@ArticleId,@TagId) ;\nSELECT setval(", sqlInfo.Sql);
        Assert.Contains("COALESCE(MAX(\"id\"), 1), MAX(\"id\") IS NOT NULL) FROM \"article_tag\";", sqlInfo.Sql);
        Assert.DoesNotContain(", false)", sqlInfo.Sql);
    }

    [Fact]
    public void BatchInsertWithoutExplicitIdLetsPostgresAdvanceSequenceNatively()
    {
        SqlTemplate template = new TestPgSqlTemplate();
        AutoIncrementRow[] rows =
        [
            new AutoIncrementRow { ArticleId = "a1", TagId = "t1" },
            new AutoIncrementRow { ArticleId = "a1", TagId = "t2" }
        ];

        SqlInfo sqlInfo = template.BuildSqlOfInsert<AutoIncrementRow>(rows, insertId: false);

        Assert.Contains("INSERT INTO \"article_tag\" (\"article_id\",\"tag_id\")", sqlInfo.Sql);
        Assert.DoesNotContain("\"id\"", sqlInfo.Sql);
        Assert.DoesNotContain("setval(", sqlInfo.Sql);
    }

    [Fact]
    public void BatchInsertWithExplicitIdSyncsSequenceWithIsCalledTrueForNonEmptyTable()
    {
        SqlTemplate template = new TestPgSqlTemplate();
        AutoIncrementRow[] rows =
        [
            new AutoIncrementRow { Id = 10, ArticleId = "a1", TagId = "t1" },
            new AutoIncrementRow { Id = 11, ArticleId = "a1", TagId = "t2" }
        ];

        SqlInfo sqlInfo = template.BuildSqlOfInsert<AutoIncrementRow>(rows, insertId: true);

        Assert.Contains("(\"id\",\"article_id\",\"tag_id\")", sqlInfo.Sql);
        Assert.Contains("SELECT setval(pg_get_serial_sequence('article_tag', 'id'), COALESCE(MAX(\"id\"), 1), MAX(\"id\") IS NOT NULL) FROM \"article_tag\";", sqlInfo.Sql);
        Assert.DoesNotContain(", false)", sqlInfo.Sql);
    }
}
