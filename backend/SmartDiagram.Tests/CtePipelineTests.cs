using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing;
using SmartDiagram.Core.Parsing.MySql;
using SmartDiagram.Core.Parsing.Oracle;
using SmartDiagram.Core.Parsing.PostgreSql;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Tests;

public class CtePipelineTests
{
    private readonly PostgreSqlParser _pgParser = new();
    private readonly TSqlScriptDomParser _tsqlParser = new();

    private const string SamplePgMultiCteSql = """
        with inner_data as (
          select distinct
            e.plant,
            e.packingno as asn,
            e.exportno,
            a.hawb,
            case when e.plant = ANY(string_to_array(lac.configvalue , ',')) and efc.newforwarder is not null then ec1.abbreviatename else ec.abbreviatename end as fwdname,
            vm.ename as pnname
          from lmdn e
          left join eppackhead c
            on c.plant = e.plant and c.packingno = e.packingno and coalesce(c.exportno,'*') = coalesce(e.exportno,'*')
          left join epexport a
            on a.plant = c.plant and a.exportno = c.exportno
          join lmdnaddress f
            on e.plant = f.plant and e.dn = f.dn and f.addresstype = 'ST'
          join lmdnitem g
            on e.plant = g.plant and e.dn = g.dn
          left join (
            select plant, packingno, sum(quantity) as quantity
            from eppackingpackage
            group by plant, packingno
          ) ep on c.plant = ep.plant and c.packingno = ep.packingno
          left join lmcontact ec on e.forwarder = ec.code and ec."type" = '2'
          left join epforwarderchangelog efc on efc.plant = e.plant and efc.dn = e.dn
          left join lmcontact ec1 on efc.newforwarder = ec1.code and ec1."type" = '2'
          left join lmapconfig lac on lac.configkey = 'ROSA_PLANT'
          left join (
            select materialno, prodname_en as ename from v_recordmat
          ) vm on g.pn = vm.materialno
        ),
        main_data as (
          select
            plant,
            asn,
            exportno,
            string_agg(distinct pnname, ',') as pnname,
            (string_agg(fwdname, ',' order by fwdname)::varchar) as fwdname
          from inner_data
          group by plant, asn, exportno
        ),
        pack_by_dim as (
          select
            a.plant,
            a.packingno,
            a.length || '*' || a.width || '*' || a.height as dim,
            count(distinct a.seq) as num,
            sum(coalesce(b.shipqty, 0)) as qty
          from (select * from eppackingpackage where tier = 1) a
          join (
            select plant, packingno, seq, parentseq, sum(shipqty) as shipqty
            from eppackingpackage
            where tier = 2
            group by plant, packingno, seq, parentseq
          ) b
            on a.plant = b.plant and a.packingno = b.packingno and a.seq = b.parentseq
          group by a.plant, a.packingno, a.seq, a.length, a.width, a.height
        ),
        pack_info as (
          select
            plant,
            packingno,
            string_agg(dim || '*' || num::text, E'\r\n' order by dim) as dim,
            sum(qty) as qty
          from pack_by_dim
          group by plant, packingno
        ),
        dn_info as (
          select a.packingno, string_agg(distinct c.name2, ',') as customername
          from lmdn a
          join lmso b on a.plant = b.plant and a.so = b.so
          join lmdnaddress c on a.plant = c.plant and a.dn = c.dn
          group by a.packingno
        ),
        cto_qty as (
          select g.packingno, round(sum(e.qty)) as ctopriorityqty
          from lmdn g
          join lmdnitem e on g.plant = e.plant and g.dn = e.dn
          join lmsoitem f on g.so = f.so and g.plant = f.plant and e.dnline = f.soline
          group by g.packingno
        ),
        wistron_platform as (
          select a.plant, a.packingno, string_agg(distinct a.model, ',') as wistronplatform
          from (
            select distinct d.plant, d.packingno, e.model
            from lmdn d
            join lmdnitem b on d.plant = b.plant and d.dn = b.dn
            join erpitemmaster e on b.plant = e.plant and b.pn = e.pn
          ) a
          group by a.plant, a.packingno
        ),
        rawdata as (
          select
            row_number() over (order by m.exportno, m.asn) as row_num,
            m.plant,
            m.asn,
            coalesce(pi.qty, 0) as qty,
            coalesce(wp.wistronplatform, '') as wistronplatform,
            array_to_string(array(select distinct v from unnest(string_to_array(m.fwdname, ',')) as v order by v), ',') as fwdname,
            coalesce(dn.customername, '') as customername,
            coalesce(cto.ctopriorityqty::text, '0') as ctopriorityqty
          from main_data m
          left join pack_info pi on m.plant = pi.plant and m.asn = pi.packingno
          left join dn_info dn on m.asn = dn.packingno
          left join cto_qty cto on m.asn = cto.packingno
          left join wistron_platform wp on m.plant = wp.plant and m.asn = wp.packingno
        )
        select row_num, plant, asn, qty, wistronplatform, fwdname, customername, ctopriorityqty
        from rawdata
        where asn is not null and asn <> ''
        order by exportno, asn
        """;

    [Theory]
    [InlineData("SELECT id::varchar, string_agg(distinct name, ',') FROM tbl", "pgsql")]
    [InlineData("SELECT v FROM unnest(string_to_array(col, ',')) AS v WHERE plant = ANY(ARRAY['P1'])", "pgsql")]
    [InlineData("SELECT STRING_AGG(name, ',') WITHIN GROUP (ORDER BY id) FROM dbo.tbl", "tsql")]
    public void DetectDialect_IdentifiesPureSqlPostgreSqlWithoutBreakingTSql(string sql, string expected)
    {
        var registry = new SqlParserRegistry([
            _tsqlParser,
            _pgParser,
            new MySqlParser(),
            new OraclePlSqlParser()
        ]);

        Assert.Equal(expected, registry.DetectDialect(sql));
    }

    [Fact]
    public void ParsePgStandaloneMultiCteQuery_DecomposesFlowLineageAndJoins()
    {
        var doc = _pgParser.Parse(SamplePgMultiCteSql);

        Assert.Equal("pgsql", doc.Dialect);
        Assert.Empty(doc.Diagnostics);
        Assert.Contains(doc.Objects, o => o.Kind == "Query");

        // All 8 CTEs + Final SELECT in Flow
        string[] expectedCtes =
        [
            "CTE inner_data", "CTE main_data", "CTE pack_by_dim", "CTE pack_info",
            "CTE dn_info", "CTE cto_qty", "CTE wistron_platform", "CTE rawdata"
        ];
        foreach (var label in expectedCtes)
        {
            Assert.Contains(doc.Nodes, n => n.Label == label);
        }
        var finalNode = Assert.Single(doc.Nodes, n => n.Label == "Final SELECT");

        // Dependency edges in Flow DAG
        FlowNode Cte(string label) => doc.Nodes.Single(n => n.Label == label);
        Assert.Contains(doc.Edges, e => e.Source == Cte("CTE inner_data").Id && e.Target == Cte("CTE main_data").Id);
        Assert.Contains(doc.Edges, e => e.Source == Cte("CTE pack_by_dim").Id && e.Target == Cte("CTE pack_info").Id);
        Assert.Contains(doc.Edges, e => e.Source == Cte("CTE main_data").Id && e.Target == Cte("CTE rawdata").Id);
        Assert.Contains(doc.Edges, e => e.Source == Cte("CTE pack_info").Id && e.Target == Cte("CTE rawdata").Id);
        Assert.Contains(doc.Edges, e => e.Source == Cte("CTE rawdata").Id && e.Target == finalNode.Id);

        // unnest(...) TVF must never be treated as a DB table
        Assert.DoesNotContain(doc.Tables, t => t.TableName.Equals("unnest", StringComparison.OrdinalIgnoreCase));

        // Data Lineage includes Local DB + CTE Pipeline cluster and full flow to Final SELECT
        Assert.NotNull(doc.Lineage);
        var cteCluster = Assert.Single(doc.Lineage!.Clusters, c => c.Kind == LineageClusterKind.Cte);
        Assert.Equal("CTE Pipeline", cteCluster.Name);
        Assert.Contains(doc.Lineage.Tables, t => t.IsCte && t.TableName == "inner_data");
        Assert.Contains(doc.Lineage.Tables, t => t.IsCte && t.TableName == "rawdata");
        Assert.Contains(doc.Lineage.Tables, t => t.IsCte && t.TableName == "Final SELECT");
        Assert.DoesNotContain(doc.Lineage.Tables, t => t.TableName.Equals("unnest", StringComparison.OrdinalIgnoreCase));

        var rawDataLineage = doc.Lineage.Tables.Single(t => t.TableName == "rawdata");
        var finalLineage = doc.Lineage.Tables.Single(t => t.TableName == "Final SELECT");
        Assert.Contains(doc.Lineage.Edges, e => e.SourceTableId == rawDataLineage.Id && e.TargetTableId == finalLineage.Id);

        // Joins Graph has per-CTE branches, coalesce-wrapped ON key, constant-ON table, self-join, and CTE rawdata joins
        Assert.NotNull(doc.JoinGraph);
        var jg = doc.JoinGraph!;
        Assert.NotNull(jg.Branches);
        Assert.Contains(jg.Branches!, b => b.Id == "cte_inner_data" && b.StatementKind == "cte");
        Assert.Contains(jg.Branches!, b => b.Id == "cte_pack_by_dim" && b.StatementKind == "cte");
        Assert.Contains(jg.Branches!, b => b.Id == "cte_rawdata" && b.StatementKind == "cte");

        // inner_data: coalesce(c.exportno) = coalesce(e.exportno) & constant ON lmapconfig
        var eppackhead = jg.Tables.First(t => t.TableName.Equals("eppackhead", StringComparison.OrdinalIgnoreCase));
        var lmdn = jg.Tables.First(t => t.TableName.Equals("lmdn", StringComparison.OrdinalIgnoreCase));
        var lmapconfig = jg.Tables.First(t => t.TableName.Equals("lmapconfig", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(jg.Edges, e =>
            e.BranchIds?.Contains("cte_inner_data") == true &&
            ((e.SourceTableId == lmdn.Id && e.TargetTableId == eppackhead.Id) ||
             (e.SourceTableId == eppackhead.Id && e.TargetTableId == lmdn.Id)) &&
            e.ColumnPairs.Any(p => p.LeftColumn.Equals("exportno", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(jg.Edges, e =>
            e.BranchIds?.Contains("cte_inner_data") == true &&
            (e.SourceTableId == lmapconfig.Id || e.TargetTableId == lmapconfig.Id));

        // pack_by_dim: self-join eppackingpackage (a) <-> eppackingpackage (b)
        var packEdges = jg.Edges.Where(e => e.BranchIds?.Contains("cte_pack_by_dim") == true).ToList();
        Assert.Single(packEdges);
        var packEdge = packEdges[0];
        Assert.NotEqual(packEdge.SourceTableId, packEdge.TargetTableId);
        Assert.Contains(packEdge.ColumnPairs, p =>
            p.LeftColumn.Equals("seq", StringComparison.OrdinalIgnoreCase) &&
            p.RightColumn.Equals("parentseq", StringComparison.OrdinalIgnoreCase));

        // rawdata: joins 5 CTEs with IsCte = true and has CTE projection + Final SELECT output projection
        var rawEdges = jg.Edges.Where(e => e.BranchIds?.Contains("cte_rawdata") == true).ToList();
        Assert.Equal(4, rawEdges.Count);
        Assert.Contains(jg.Tables, t => t.IsCte && t.TableName == "pack_info");
        Assert.Contains(jg.Projections!, p => p.OperationKind == "cte" && p.BranchId == "cte_rawdata" && p.Columns.Count >= 6);
        Assert.Contains(jg.Projections!, p => p.BranchId == "final_select" && p.OperationKind == "select" && p.ViewName == "Final SELECT" && p.TargetTableName == "rawdata");
    }

    [Fact]
    public void ParseTSqlStandaloneMultiCteQuery_DecomposesCtePipelineAndLineage()
    {
        const string tsqlCte = """
            WITH cte_emp AS (
                SELECT e.emp_id, e.dept_id, d.dept_name
                FROM dbo.employees e
                INNER JOIN dbo.departments d ON e.dept_id = d.dept_id
            ),
            cte_summary AS (
                SELECT dept_id, dept_name, COUNT(*) AS emp_cnt
                FROM cte_emp
                GROUP BY dept_id, dept_name
            )
            SELECT dept_id, dept_name, emp_cnt FROM cte_summary;
            """;

        var doc = _tsqlParser.Parse(tsqlCte);

        Assert.Empty(doc.Diagnostics);
        Assert.Contains(doc.Nodes, n => n.Label == "CTE cte_emp");
        Assert.Contains(doc.Nodes, n => n.Label == "CTE cte_summary");
        Assert.Contains(doc.Nodes, n => n.Label == "Final SELECT");
        Assert.NotNull(doc.Lineage);
        Assert.Contains(doc.Lineage!.Clusters, c => c.Kind == LineageClusterKind.Cte);
        Assert.Contains(doc.Lineage.Tables, t => t.IsCte && t.TableName == "Final SELECT");
    }
}
