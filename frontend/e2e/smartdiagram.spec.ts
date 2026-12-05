import { expect, test, type Page } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';

const SCREENSHOTS_DIR = path.resolve(import.meta.dirname, 'screenshots');
const PROCEDURE_SQL_PATH = fs.existsSync(path.resolve(import.meta.dirname, '../../SQL-Test/t-sql_procedure.sql'))
  ? path.resolve(import.meta.dirname, '../../SQL-Test/t-sql_procedure.sql')
  : path.resolve(import.meta.dirname, '../../procedure.sql');
const PROCEDURE_SQL = fs.readFileSync(PROCEDURE_SQL_PATH, 'utf-8');

const CHILD_PROC_SQL = `CREATE PROCEDURE [dbo].[P_EmpSyn_PlantControl_v25062501]
AS
BEGIN
    IF EXISTS (SELECT 1 FROM dbo.tmp_emp_dev WHERE status = 0 AND flag = 4)
    BEGIN
        INSERT INTO [WVNFACESYNC].[WVNFACESYNC].dbo.syn_emp_dev
            (EmpNo, EmpCh, EmpStatus, Dev_Use, Dev_Type, ICNo, HireDate, ResignDate, InsertTime, sync_state)
        SELECT DISTINCT
            a.EmpNo, a.ChName, '1', b.description, b.description,
            a.ICNo, ISNULL(a.HireDate, GETDATE()), '2099-01-01', GETDATE(), 0
        FROM dbo.co_tempemployees a
        INNER JOIN dbo.as_para b ON a.PlantID = b.ParaValue AND b.ParaName = 'PlantFaceGroup'
        WHERE ISNULL(a.IsResign, '') = '';

        UPDATE dbo.tmp_emp_dev
        SET status = 7, processtime = GETDATE()
        WHERE status = 0 AND flag = 4;
    END
END;`;

const TRIGGER_SQL = `CREATE TRIGGER [dbo].[TR_co_employees_Audit]
ON [dbo].[co_employees]
AFTER INSERT, UPDATE
AS
BEGIN
    INSERT INTO dbo.co_employees_audit (EmpNo, ICNo, ActionType, ChangedAt)
    SELECT
        i.EmpNo,
        i.ICNo,
        CASE WHEN d.EmpNo IS NULL THEN 'INSERT' ELSE 'UPDATE' END,
        GETDATE()
    FROM INSERTED i
    LEFT JOIN DELETED d ON i.EmpNo = d.EmpNo;
END;`;

const PGSQL_FIXTURE = `CREATE OR REPLACE PROCEDURE public.sync_employees(p_batch_id INT)
LANGUAGE plpgsql
AS $$
DECLARE
    v_row RECORD;
BEGIN
    IF p_batch_id > 0 THEN
        INSERT INTO public.emp_target (emp_no, status)
        SELECT emp_no, 'ACTIVE' FROM public.emp_staging WHERE batch_id = p_batch_id
        ON CONFLICT (emp_no) DO UPDATE SET status = EXCLUDED.status;
    ELSIF p_batch_id = 0 THEN
        RAISE NOTICE 'Empty batch';
    ELSE
        FOR v_row IN SELECT emp_no FROM public.emp_staging LOOP
            UPDATE public.emp_target SET status = 'RETRY' WHERE emp_no = v_row.emp_no;
            EXIT WHEN v_row.emp_no IS NULL;
        END LOOP;
    END IF;

    CALL public.notify_sync_done(p_batch_id);
EXCEPTION
    WHEN OTHERS THEN
        INSERT INTO public.sync_errors (msg) VALUES ('failed');
        RAISE EXCEPTION 'Sync error';
END;
$$;`;

const MYSQL_FIXTURE = `DELIMITER //
CREATE PROCEDURE \`sp_reconcile_orders\`(IN p_days INT)
BEGIN
    DECLARE v_cnt INT DEFAULT 0;
    DECLARE EXIT HANDLER FOR SQLEXCEPTION
    BEGIN
        ROLLBACK;
        INSERT INTO \`err_logs\`(\`msg\`) VALUES('mysql error');
    END;

    START TRANSACTION;

    IF p_days > 0 THEN
        INSERT INTO \`orders_archive\`(\`id\`, \`total\`)
        SELECT \`id\`, \`total\` FROM \`orders_live\`
        ON DUPLICATE KEY UPDATE \`total\` = VALUES(\`total\`);
    ELSEIF p_days = 0 THEN
        REPEAT
            SET v_cnt = v_cnt + 1;
            IF v_cnt >= 3 THEN
                LEAVE;
            END IF;
        UNTIL v_cnt > 5 END REPEAT;
    END IF;

    CALL \`sp_notify_reconcile\`();
    COMMIT;
END //
DELIMITER ;`;

const ORACLE_FIXTURE = `CREATE OR REPLACE PACKAGE BODY PKG_HR_SYNC IS
    PROCEDURE SP_SYNC_EMP(p_org_id IN NUMBER) IS
        v_count NUMBER := 0;
    BEGIN
        IF p_org_id > 0 THEN
            MERGE INTO hr_employees t
            USING hr_staging@ERP_DBLINK s ON (t.emp_id = s.emp_id)
            WHEN MATCHED THEN UPDATE SET t.full_name = s.full_name;
        ELSIF p_org_id = 0 THEN
            FOR rec IN (SELECT emp_id FROM hr_staging@ERP_DBLINK) LOOP
                DBMS_OUTPUT.PUT_LINE(rec.emp_id);
            END LOOP;
        ELSE
            EXECUTE IMMEDIATE 'TRUNCATE TABLE hr_tmp';
        END IF;
    EXCEPTION
        WHEN OTHERS THEN
            INSERT INTO hr_err_log(msg) VALUES ('oracle err');
            ROLLBACK;
    END SP_SYNC_EMP;
END PKG_HR_SYNC;
/`;

async function setSqlInEditor(page: Page, sql: string) {
  await page.evaluate((text) => {
    const win = window as unknown as { __setSmartDiagramSql?: (s: string) => void };
    if (!win.__setSmartDiagramSql) {
      throw new Error('__setSmartDiagramSql helper not registered');
    }
    win.__setSmartDiagramSql(text);
  }, sql);
  await page.waitForTimeout(600);
}

async function setWorkspaceTabs(
  page: Page,
  tabs: Array<{ fileId: string; fileName: string; dialect: string; sql: string }>
) {
  await page.evaluate(async (items) => {
    const win = window as unknown as {
      __setSmartDiagramWorkspace?: (t: typeof items) => Promise<void>;
    };
    if (!win.__setSmartDiagramWorkspace) {
      throw new Error('__setSmartDiagramWorkspace helper not registered');
    }
    await win.__setSmartDiagramWorkspace(items);
  }, tabs);
  await page.waitForTimeout(600);
}

async function loadProcedureSql(page: Page) {
  await page.goto('/');
  await expect(page.getByTestId('btn-parse-now')).toBeVisible();
  await expect(page.getByTestId('btn-load-sample')).toHaveCount(0);
  await expect(page.getByTestId('btn-load-workspace-sample')).toHaveCount(0);
  await expect(page.getByTestId('btn-load-dialect-preset')).toHaveCount(0);

  await setSqlInEditor(page, PROCEDURE_SQL);
  await expect(page.getByTestId('active-object-name')).toContainText('P_EmpSyn_new_v250625', {
    timeout: 15000,
  });
  await expect(page.getByTestId('flow-node').first()).toBeVisible({ timeout: 15000 });
  // Give React Flow fitView animation a short moment to settle
  await page.waitForTimeout(450);
}

test.describe('SmartDiagram E2E', () => {
  test('01 - Load real procedure.sql and render execution flow overview', async ({ page }) => {
    await loadProcedureSql(page);

    await expect(page.getByTestId('diagnostics-banner')).toHaveCount(0);
    const nodeCount = await page.getByTestId('flow-node').count();
    expect(nodeCount).toBeGreaterThanOrEqual(20);

    const groupCount = await page.getByTestId('flow-group').count();
    expect(groupCount).toBeGreaterThanOrEqual(2);
    await expect(page.getByTestId('flow-layout-compact')).toHaveAttribute('aria-pressed', 'true');

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '01-sample-procedure-overview.png'),
      fullPage: false,
    });
  });

  test('02 - Click node opens Inspector and highlights line in Monaco', async ({ page }) => {
    await loadProcedureSql(page);

    // Click the EXEC P_EmpSyn_PlantControl_v25062501 node
    const execNode = page.locator('[data-testid="flow-node"][data-node-kind="exec"]').first();
    await expect(execNode).toBeVisible();
    await execNode.click({ force: true });

    const inspector = page.getByTestId('inspector-panel');
    await expect(inspector).toBeVisible();
    await expect(inspector).toContainText('P_EmpSyn_PlantControl_v25062501');

    // Verify Monaco line highlight decoration is applied
    await expect(page.locator('.monaco-highlighted-span').first()).toBeVisible({ timeout: 5000 });

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '02-node-selected-inspector-sync.png'),
      fullPage: false,
    });

    // Zoom in and verify clicking another node does NOT zoom out / reset viewport
    const zoomInBtn = page.locator('.react-flow__controls-zoomin');
    await zoomInBtn.click();
    await zoomInBtn.click();
    await zoomInBtn.click();
    await page.waitForTimeout(250);

    const execNodeId = await execNode.getAttribute('data-node-id');
    const viewport = page.locator('.react-flow__viewport');
    const zoomedTransform = await viewport.evaluate((el) => (el as HTMLElement).style.transform);

    const canvasBox = await page.locator('.react-flow').boundingBox();
    expect(canvasBox).not.toBeNull();

    const allNodes = page.getByTestId('flow-node');
    const count = await allNodes.count();
    let inViewIdx = -1;
    for (let i = 0; i < count; i++) {
      const candidate = allNodes.nth(i);
      const cid = await candidate.getAttribute('data-node-id');
      if (cid === execNodeId) continue;
      const box = await candidate.boundingBox();
      if (
        box &&
        box.x >= canvasBox!.x + 4 &&
        box.y >= canvasBox!.y + 4 &&
        box.x + box.width <= canvasBox!.x + canvasBox!.width - 4 &&
        box.y + box.height <= canvasBox!.y + canvasBox!.height - 4
      ) {
        inViewIdx = i;
        break;
      }
    }
    expect(inViewIdx).toBeGreaterThanOrEqual(0);
    await allNodes.nth(inViewIdx).click({ force: true });
    await page.waitForTimeout(350);

    const afterClickTransform = await viewport.evaluate((el) => (el as HTMLElement).style.transform);
    expect(afterClickTransform).toBe(zoomedTransform);
  });

  test('03 - Collapse group and toggle noise filters without breaking flow', async ({ page }) => {
    await loadProcedureSql(page);

    const initialNodes = await page.getByTestId('flow-node').count();

    // Collapse the first group
    const toggleBtn = page.getByTestId('toggle-group').first();
    await expect(toggleBtn).toBeVisible();
    await toggleBtn.click({ force: true });
    await page.waitForTimeout(350);

    const afterCollapseNodes = await page.getByTestId('flow-node').count();
    expect(afterCollapseNodes).toBeLessThan(initialNodes);
    await expect(page.locator('[data-testid="flow-group"][data-collapsed="true"]').first()).toBeVisible();

    // Open Filters popover and toggle PRINT filter ON -> count increases, then OFF -> count returns
    await page.getByTestId('btn-filters-menu').click();
    await expect(page.getByTestId('filters-dropdown')).toBeVisible();

    const printFilter = page.getByTestId('filter-print');
    await printFilter.click();
    await page.waitForTimeout(350);
    const withPrintNodes = await page.getByTestId('flow-node').count();
    expect(withPrintNodes).toBeGreaterThan(afterCollapseNodes);

    await printFilter.click();
    await page.waitForTimeout(350);
    const backNodes = await page.getByTestId('flow-node').count();
    expect(backNodes).toBe(afterCollapseNodes);

    // Close Filters popover cleanly before screenshot
    await page.getByTestId('btn-filters-menu').click();
    await expect(page.getByTestId('filters-dropdown')).toBeHidden();

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '03-group-collapsed-and-filters.png'),
      fullPage: false,
    });
  });

  test('04 - Focus mode by Linked Server highlights matching nodes and dims others', async ({ page }) => {
    await loadProcedureSql(page);

    await page.getByTestId('focus-select').selectOption('server:WVNFACESYNC');
    await page.waitForTimeout(350);

    const focusedCount = await page.locator('[data-testid="flow-node"][data-focused="true"]').count();
    const dimmedCount = await page.locator('[data-testid="flow-node"][data-dimmed="true"]').count();
    expect(focusedCount).toBeGreaterThan(0);
    expect(dimmedCount).toBeGreaterThan(0);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '04-table-server-focus.png'),
      fullPage: false,
    });
  });

  test('05 - Trigger with INSERTED/DELETED, IF/ELSE, WHILE/BREAK, and TRY/CATCH', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByTestId('btn-parse-now')).toBeVisible();

    const triggerSql = `CREATE TRIGGER [dbo].[TR_Employees_Audit]
ON [dbo].[co_employees]
AFTER INSERT, UPDATE
AS
BEGIN
    DECLARE @retry INT = 0;

    BEGIN TRY
        BEGIN TRANSACTION;

        IF EXISTS (SELECT 1 FROM DELETED)
        BEGIN
            INSERT INTO dbo.co_employees_his (EmpNo, ICNo, ActionType)
            SELECT i.EmpNo, i.ICNo, 'UPDATE'
            FROM INSERTED i
            INNER JOIN DELETED d ON i.EmpNo = d.EmpNo;
        END
        ELSE
        BEGIN
            WHILE @retry < 3
            BEGIN
                INSERT INTO [WVNFACESYNC].[WVNFACESYNC].dbo.syn_emp_dev (EmpNo, EmpStatus)
                SELECT EmpNo, '1' FROM INSERTED;

                IF @@ROWCOUNT = 0
                    BREAK;

                SET @retry = @retry + 1;
            END
        END

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        ROLLBACK TRANSACTION;
        INSERT INTO dbo.ErrorLog (Msg) VALUES (ERROR_MESSAGE());
    END CATCH
END;`;

    await setSqlInEditor(page, triggerSql);
    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(450);

    const triggerEntry = page.locator('[data-testid="flow-node"][data-node-kind="triggerEntry"]');
    await expect(triggerEntry).toBeVisible();
    await expect(triggerEntry).toContainText('co_employees');

    await expect(page.locator('[data-testid="flow-group"][data-group-kind="tryBlock"]')).toBeVisible();
    await expect(page.locator('[data-testid="flow-group"][data-group-kind="catchBlock"]')).toBeVisible();
    await expect(page.locator('[data-testid="flow-group"][data-group-kind="whileLoop"]')).toBeVisible();

    // Click the INSERT inside IF True to verify INSERTED & DELETED virtual badges in Inspector
    const insNode = page.locator('[data-testid="flow-node"][data-node-kind="insert"]').first();
    await insNode.click({ force: true });
    await expect(page.getByTestId('inspector-panel')).toContainText('VIRTUAL');
    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(300);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '05-trigger-and-control-flow.png'),
      fullPage: false,
    });
  });

  test('06 - Syntax error displays clickable Diagnostics banner with line & column', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByTestId('btn-parse-now')).toBeVisible();

    await setSqlInEditor(
      page,
      `CREATE PROCEDURE dbo.BadProc
AS
BEGIN
    SELECT FROM WHERE
END`
    );

    const banner = page.getByTestId('diagnostics-banner');
    await expect(banner).toBeVisible({ timeout: 10000 });
    await expect(banner).toContainText('L4:');

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '06-syntax-error-diagnostics.png'),
      fullPage: false,
    });
  });

  test('07 - Data Lineage groups Local DB + Linked Servers and highlights table upstream/downstream', async ({ page }) => {
    await loadProcedureSql(page);

    await page.getByTestId('view-lineage').click();
    await expect(page.getByTestId('lineage-cluster').first()).toBeVisible({ timeout: 15000 });
    await page.waitForTimeout(450);

    await expect(page.locator('[data-testid="lineage-cluster"][data-cluster-name="Local DB"]')).toBeVisible();
    await expect(page.locator('[data-testid="lineage-cluster"][data-cluster-name="WVNDOOR"]')).toBeVisible();
    await expect(page.locator('[data-testid="lineage-cluster"][data-cluster-name="WVNFACESYNC"]')).toBeVisible();

    const empTable = page.locator('[data-testid="lineage-table"][data-table-name="co_employees"]').first();
    await empTable.click({ force: true });
    await expect(page.getByTestId('inspector-panel')).toBeVisible();
    await expect(page.getByTestId('inspector-panel')).toContainText('SQL Steps Touching Table');

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '07-data-lineage-procedure.png'),
      fullPage: false,
    });
  });

  test('08 - Multi-file workspace links EXEC & Trigger and supports Inline Expand', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByTestId('btn-parse-now')).toBeVisible();
    await setWorkspaceTabs(page, [
      { fileId: 'tab-main', fileName: 'P_EmpSyn_new_v250625.sql', dialect: 'tsql', sql: PROCEDURE_SQL },
      { fileId: 'tab-plant', fileName: 'P_EmpSyn_PlantControl_v25062501.sql', dialect: 'tsql', sql: CHILD_PROC_SQL },
      { fileId: 'tab-trigger', fileName: 'TR_co_employees_Audit.sql', dialect: 'tsql', sql: TRIGGER_SQL },
    ]);
    await expect(page.getByTestId('workspace-tab')).toHaveCount(3, { timeout: 15000 });
    await expect(page.getByTestId('flow-node').first()).toBeVisible({ timeout: 15000 });
    await page.waitForTimeout(450);

    const execNode = page.locator('[data-testid="flow-node"][data-node-kind="exec"]').first();
    await expect(execNode).toBeVisible();
    const inlineBtn = execNode.getByTestId('btn-inline-expand');
    await expect(inlineBtn).toBeVisible();
    await inlineBtn.click({ force: true });
    await page.waitForTimeout(500);

    await expect(page.locator('[data-testid="flow-group"][data-group-kind="expandedExec"]').first()).toBeVisible();

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '08-multitab-exec-trigger-inline-expand.png'),
      fullPage: false,
    });
  });

  test('09 - Drill-down from EXEC opens child tab with Breadcrumb navigation back', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByTestId('btn-parse-now')).toBeVisible();
    await setWorkspaceTabs(page, [
      { fileId: 'tab-main', fileName: 'P_EmpSyn_new_v250625.sql', dialect: 'tsql', sql: PROCEDURE_SQL },
      { fileId: 'tab-plant', fileName: 'P_EmpSyn_PlantControl_v25062501.sql', dialect: 'tsql', sql: CHILD_PROC_SQL },
      { fileId: 'tab-trigger', fileName: 'TR_co_employees_Audit.sql', dialect: 'tsql', sql: TRIGGER_SQL },
    ]);
    await expect(page.getByTestId('workspace-tab')).toHaveCount(3, { timeout: 15000 });
    await expect(page.getByTestId('flow-node').first()).toBeVisible({ timeout: 15000 });
    await page.waitForTimeout(450);

    const execNode = page.locator('[data-testid="flow-node"][data-node-kind="exec"]').first();
    await execNode.getByTestId('btn-drill-down').click({ force: true });
    await page.waitForTimeout(500);

    const breadcrumb = page.getByTestId('breadcrumb-bar');
    await expect(breadcrumb).toBeVisible();
    await expect(breadcrumb).toContainText('P_EmpSyn_new_v250625');
    await expect(breadcrumb).toContainText('P_EmpSyn_PlantControl_v25062501');
    await expect(page.getByTestId('active-object-name')).toContainText('P_EmpSyn_PlantControl_v25062501');

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '09-drilldown-breadcrumb.png'),
      fullPage: false,
    });

    // Click parent breadcrumb to navigate back
    await breadcrumb.locator('button').first().click();
    await expect(page.getByTestId('active-object-name')).toContainText('P_EmpSyn_new_v250625');
  });

  test('10 - Export Menu renders Mermaid diagram & Markdown CRUD Matrix modal', async ({ page }) => {
    await loadProcedureSql(page);

    await page.getByTestId('btn-export-menu').click();
    await page.getByTestId('export-mermaid-preview').click();

    const modal = page.getByTestId('export-modal');
    await expect(modal).toBeVisible();
    await expect(page.getByTestId('export-preview-content')).toContainText('flowchart TD');

    await page.getByTestId('tab-markdown').click();
    await expect(page.getByTestId('export-preview-content')).toContainText('CRUD Table Impact Matrix');
    await expect(page.getByTestId('export-preview-content')).toContainText('co_employees');

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '10-export-mermaid-and-artifacts.png'),
      fullPage: false,
    });
  });

  test('11 - PostgreSQL (PL/pgSQL) plugin parses $$ block, ELSIF, FOR loop, EXCEPTION & Trigger', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByTestId('btn-parse-now')).toBeVisible();

    await setWorkspaceTabs(page, [
      { fileId: 'tab-1', fileName: 'sync_employees_pg.sql', dialect: 'pgsql', sql: PGSQL_FIXTURE },
    ]);
    await page.waitForTimeout(600);

    await expect(page.getByTestId('diagnostics-banner')).toHaveCount(0);
    await expect(page.getByTestId('active-object-name')).toContainText('sync_employees');
    await expect(page.locator('[data-testid="flow-group"][data-group-kind="tryBlock"]')).toBeVisible();
    await expect(page.locator('[data-testid="flow-group"][data-group-kind="catchBlock"]')).toBeVisible();
    await expect(page.locator('[data-testid="flow-group"][data-group-kind="whileLoop"]')).toBeVisible();
    await expect(page.locator('[data-testid="flow-node"][data-node-kind="exec"]')).toBeVisible();

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '11-postgresql-plpgsql-flow.png'),
      fullPage: false,
    });
  });

  test('12 - MySQL and Oracle PL/SQL plugins parse routines, DBLink, Merge, and Dynamic SQL', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByTestId('btn-parse-now')).toBeVisible();

    // First verify MySQL plugin
    await setWorkspaceTabs(page, [
      { fileId: 'tab-1', fileName: 'reconcile_orders_mysql.sql', dialect: 'mysql', sql: MYSQL_FIXTURE },
    ]);
    await page.waitForTimeout(550);
    await expect(page.getByTestId('diagnostics-banner')).toHaveCount(0);
    await expect(page.getByTestId('active-object-name')).toContainText('sp_reconcile_orders');
    await expect(page.locator('[data-testid="flow-group"][data-group-kind="catchBlock"]')).toBeVisible();

    // Then switch to Oracle plugin & capture screenshot
    await setWorkspaceTabs(page, [
      { fileId: 'tab-1', fileName: 'pkg_hr_sync_oracle.sql', dialect: 'oracle', sql: ORACLE_FIXTURE },
    ]);
    await page.waitForTimeout(550);
    await expect(page.getByTestId('diagnostics-banner')).toHaveCount(0);
    await expect(page.getByTestId('active-object-name')).toContainText('PKG_HR_SYNC.SP_SYNC_EMP');
    await expect(page.locator('[data-testid="flow-node"][data-node-kind="merge"]')).toBeVisible();

    const dynExec = page.locator('[data-testid="flow-node"][data-node-kind="exec"]').first();
    await dynExec.click({ force: true });
    await expect(page.getByTestId('inspector-panel')).toContainText('Dynamic SQL detected');
    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(300);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '12-mysql-and-oracle-plugins.png'),
      fullPage: false,
    });
  });

  test('13 - SQL View parses CTE & UNION flow, shows VIEW lineage badge, and links from Procedure', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByTestId('btn-parse-now')).toBeVisible();

    const procSql = `CREATE PROCEDURE dbo.usp_LoadReport
AS
BEGIN
    INSERT INTO dbo.Daily_Report (EmpNo, DeptName)
    SELECT EmpNo, DeptName
    FROM dbo.v_EmployeeConsolidated;
END;`;

    const viewSql = `CREATE OR ALTER VIEW dbo.v_EmployeeConsolidated
AS
WITH ActiveStaff AS (
    SELECT EmpNo, DeptId
    FROM dbo.Employees
    WHERE IsActive = 1
)
SELECT a.EmpNo, d.DeptName
FROM ActiveStaff a
INNER JOIN dbo.Departments d ON a.DeptId = d.DeptId
UNION ALL
SELECT e.EmpNo, 'External' AS DeptName
FROM [HR_SRV].[HR_DB].dbo.hr_staff e;`;

    await setWorkspaceTabs(page, [
      { fileId: 'tab-proc', fileName: 'usp_LoadReport.sql', dialect: 'tsql', sql: procSql },
      { fileId: 'tab-view', fileName: 'v_EmployeeConsolidated.sql', dialect: 'tsql', sql: viewSql },
    ]);
    await expect(page.getByTestId('workspace-tab')).toHaveCount(2, { timeout: 15000 });
    await page.waitForTimeout(450);

    // Procedure INSERT node links to View and allows drill-down
    const insNode = page.locator('[data-testid="flow-node"][data-node-kind="insert"]').first();
    await expect(insNode).toContainText('View: dbo.v_EmployeeConsolidated');
    await insNode.getByTestId('btn-drill-down').click({ force: true });
    await page.waitForTimeout(500);

    await expect(page.getByTestId('active-object-name')).toContainText('dbo.v_EmployeeConsolidated');
    await expect(page.getByTestId('breadcrumb-bar')).toContainText('dbo.v_EmployeeConsolidated');

    // Switch to Lineage View and verify VIEW badge & Inspector
    await page.getByTestId('view-lineage').click();
    await expect(page.getByTestId('lineage-cluster').first()).toBeVisible({ timeout: 15000 });
    await page.waitForTimeout(450);

    const viewLineageCard = page.locator('[data-testid="lineage-table"][data-table-name="v_EmployeeConsolidated"]').first();
    await expect(viewLineageCard.getByTestId('view-badge')).toHaveText('VIEW');
    await viewLineageCard.click({ force: true });
    await expect(page.getByTestId('inspector-panel')).toContainText('Lineage View');
    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(350);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '13-sql-view-lineage-and-flow.png'),
      fullPage: false,
    });
  });

  test('14 - Joins view renders table join graph with join keys and Inspector sync', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByTestId('btn-parse-now')).toBeVisible();

    const oracleJoinView = `CREATE OR REPLACE VIEW V_SHIPPING_SUMMARY AS
(
SELECT DISTINCT
    o.order_no,
    c.customer_name,
    i.item_name,
    ct.country_name
FROM
    ORD_HEADER o,
    ORD_ITEM ol,
    CUSTOMERS c,
    ITEM_MASTER i,
    COUNTRIES ct
WHERE
    o.plant = ol.plant
    AND o.order_no = ol.order_no
    AND o.customer_id = c.customer_id
    AND ol.plant = i.plant
    AND ol.item_no = i.item_no
    AND c.country_code = ct.code(+)
);`;

    await setWorkspaceTabs(page, [
      { fileId: 'tab-1', fileName: 'V_SHIPPING_SUMMARY.sql', dialect: 'oracle', sql: oracleJoinView },
    ]);
    await page.waitForTimeout(550);
    await expect(page.getByTestId('diagnostics-banner')).toHaveCount(0);

    await page.getByTestId('view-joins').click();
    await expect(page.getByTestId('join-table')).toHaveCount(5, { timeout: 15000 });
    await expect(page.getByTestId('join-view-output')).toBeVisible();
    await expect(page.getByTestId('join-view-output')).toContainText('V_SHIPPING_SUMMARY');
    await page.waitForTimeout(450);

    // Inspect View SELECT output projection panel
    const projBtn = page.getByTestId('btn-view-projection');
    await expect(projBtn).toContainText('V_SHIPPING_SUMMARY (4 cols)');
    await projBtn.click();
    const inspector = page.getByTestId('inspector-panel');
    await expect(inspector).toContainText('VIEW SELECT OUTPUT (4)');
    await expect(inspector.getByTestId('projection-col-row')).toHaveCount(4);

    // Click ORD_ITEM table to highlight its join neighbors and check Selected Columns + Join Connections
    const itemNode = page.locator('[data-testid="join-table"][data-table-name="ORD_ITEM"]').first();
    await itemNode.click({ force: true });
    await expect(inspector).toBeVisible();
    await expect(inspector).toContainText('Join Connections');
    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(350);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '14-joins-graph-view.png'),
      fullPage: false,
    });
  });

  test('15 - Oracle anonymous block parses all DML and renders indirect ConditionGuard lineage', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByTestId('btn-parse-now')).toBeVisible();

    const oracleAnonSql = `declare
  v_order_id VARCHAR2(100) := 'ORD-1001';
  v_cnt1     NUMBER;
  v_cnt2     NUMBER;
begin
  if v_order_id is null then
    raise_application_error(-20001, 'order_id is required');
  end if;

  select count(*)
    into v_cnt1
    from app.orders a
   where a.order_id = v_order_id
     and a.status = 'Open';

  select count(*)
    into v_cnt2
    from app.shipments a
   where a.order_id = v_order_id
     and a.status = 'Open';

  if v_cnt1 = 1 and v_cnt2 = 1 then
    update app.orders a
       set a.status = 'Pending'
     where a.order_id = v_order_id
       and a.status = 'Open';

    update app.shipments a
       set a.status = 'Assign'
     where a.order_id = v_order_id
       and a.status = 'Open';
  end if;

exception
  when others then
    dbms_output.put_line('Error: ' || SQLERRM);
end;`;

    await setWorkspaceTabs(page, [
      { fileId: 'tab-1', fileName: 'anon_block.sql', dialect: 'oracle', sql: oracleAnonSql },
    ]);
    await page.waitForTimeout(550);
    await expect(page.getByTestId('diagnostics-banner')).toHaveCount(0);

    await page.getByTestId('view-lineage').click();
    await expect(page.getByTestId('lineage-table')).toHaveCount(2, { timeout: 15000 });
    await expect(page.getByTestId('toggle-indirect-lineage')).toContainText('Indirect (2)');
    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(450);

    const ordersNode = page.locator('[data-testid="lineage-table"]', { hasText: 'orders' }).first();
    const shipmentsNode = page.locator('[data-testid="lineage-table"]', { hasText: 'shipments' }).first();
    await expect(ordersNode).toContainText('2x');
    await expect(ordersNode).toContainText('R');
    await expect(ordersNode).toContainText('U');
    await expect(shipmentsNode).toContainText('2x');
    await expect(shipmentsNode).toContainText('R');
    await expect(shipmentsNode).toContainText('U');

    // Click an indirect edge to inspect ConditionGuard details & variables
    await page.locator('.react-flow__edge').first().dispatchEvent('click');
    const inspector = page.getByTestId('inspector-panel');
    await expect(inspector).toBeVisible();
    await expect(inspector).toContainText('Condition Guard');
    await expect(inspector.getByTestId('inspector-via-var').first()).toBeVisible();

    // Toggle indirect edges off then back on
    await page.getByTestId('toggle-indirect-lineage').click();
    await page.waitForTimeout(300);
    await expect(page.locator('.react-flow__edge')).toHaveCount(0);

    await page.getByTestId('toggle-indirect-lineage').click();
    await page.waitForTimeout(350);
    await expect(page.locator('.react-flow__edge')).toHaveCount(2);

    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(350);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '15-oracle-anonymous-indirect-lineage.png'),
      fullPage: false,
    });
  });

  test('16 - Complex wrapped UNION Oracle View renders View Output card, Branch selector & Filter toggle', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByTestId('btn-parse-now')).toBeVisible();

    const complexViewSql = `CREATE OR REPLACE VIEW V_HOLD_REPORT
(hold_type, order_no, part_no, geo, asn_date)
AS
SELECT "HOLDTYPE", a.mo "MO", "PN", "GEO", "ASN_DATE"
FROM (
    SELECT hold.holdtype, hold.mo, ppu.pn, sh.region GEO, asn.createdate ASN_DATE
    FROM (
        SELECT DECODE(L.mo, NULL, DECODE(L.usn, NULL, 'PN', 'USN'), 'MO') holdtype, L.mo, L.usn, L.pn, L.plant
        FROM core_hold L
        WHERE L.plant = 'P1'
    ) hold,
    ship_item ppu, deliv_hdr dh, asn_ctrl asn, sales_hdr sh
    WHERE hold.usn = ppu.usn(+)
      AND hold.plant = ppu.plant(+)
      AND ppu.plant = dh.plant(+)
      AND ppu.dn = dh.dn(+)
      AND dh.pack_no = asn.pack_no(+)
      AND dh.so = sh.so(+)
      AND NOT EXISTS (
          SELECT 0 FROM deliv_hdr a, deliv_item b
          WHERE a.plant = b.plant AND a.dn = b.dn AND b.pn = hold.pn
      )
    UNION
    -- 2.0 CTO Flow
    SELECT hold.holdtype, hold.mo, ppu.pn, sh.region GEO, asn.createdate ASN_DATE
    FROM (
        SELECT DECODE(L.mo, NULL, DECODE(L.usn, NULL, 'PN', 'USN'), 'MO') holdtype, L.mo, L.usn, L.pn, L.plant
        FROM core_hold L
        WHERE L.plant = 'P1'
    ) hold,
    sfc_pack ppu, deliv_hdr dh, asn_ctrl asn, sales_hdr sh
    WHERE hold.usn = ppu.usn
      AND hold.plant = ppu.plant
      AND ppu.so = dh.so(+)
      AND dh.pack_no = asn.pack_no(+)
      AND dh.so = sh.so(+)
) a, sfc_pack b, sfc_pack c
WHERE a.usn = b.usn(+)
  AND a.mo = c.mo(+);`;

    await setWorkspaceTabs(page, [
      { fileId: 'tab-1', fileName: 'V_HOLD_REPORT.sql', dialect: 'oracle', sql: complexViewSql },
    ]);
    await page.waitForTimeout(550);
    await expect(page.getByTestId('diagnostics-banner')).toHaveCount(0);

    await page.getByTestId('view-joins').click();
    await expect(page.getByTestId('join-view-output')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('join-view-output')).toContainText('V_HOLD_REPORT');
    await expect(page.getByTestId('join-view-output')).toContainText('VIEW · 5 cols');

    // Filter-only NOT EXISTS table (deliv_item) hidden by default, shown when toggled ON
    await expect(page.locator('[data-testid="join-table"][data-table-name="deliv_item"]')).toHaveCount(0);
    const filterToggle = page.getByTestId('toggle-filter-joins');
    await expect(filterToggle).toContainText('NOT EXISTS (1)');
    await filterToggle.click();
    await expect(page.locator('[data-testid="join-table"][data-table-name="deliv_item"]')).toHaveCount(1);
    await expect(page.getByTestId('join-filter-badge')).toBeVisible();
    await filterToggle.click();
    await expect(page.locator('[data-testid="join-table"][data-table-name="deliv_item"]')).toHaveCount(0);

    // Branch selector filters to Branch 2 and back to All
    const branchSelect = page.getByTestId('join-branch-select');
    await expect(branchSelect).toBeVisible();
    await branchSelect.selectOption('b_2');
    await expect(page.locator('[data-testid="join-table"][data-table-name="ship_item"]')).toHaveCount(0);
    await branchSelect.selectOption('');
    await expect(page.locator('[data-testid="join-table"][data-table-name="ship_item"]')).toHaveCount(1);

    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(450);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '16-complex-view-joins-output-card.png'),
      fullPage: false,
    });
  });

  test('17 - Toggle SQL Editor pane expands diagram canvas to full width and restores cleanly', async ({
    page,
  }) => {
    await loadProcedureSql(page);
    const editorPane = page.getByTestId('sql-editor-pane');
    const toggleBtn = page.getByTestId('btn-toggle-editor');
    const flowSurface = page.locator('.react-flow').first();

    await expect(editorPane).toBeVisible({ timeout: 10000 });
    await expect(flowSurface).toBeVisible();
    await expect(toggleBtn).toHaveAttribute('aria-pressed', 'true');

    const initialEditorBox = await editorPane.boundingBox();
    const initialCanvasBox = await flowSurface.boundingBox();
    expect(initialEditorBox).not.toBeNull();
    expect(initialCanvasBox).not.toBeNull();
    expect(initialEditorBox!.width).toBeGreaterThan(200);

    // Collapse SQL Editor via toolbar button
    await toggleBtn.click();
    await expect(editorPane).toBeHidden();
    await expect(toggleBtn).toHaveAttribute('aria-pressed', 'false');
    await page.waitForTimeout(250);

    const expandedCanvasBox = await flowSurface.boundingBox();
    expect(expandedCanvasBox).not.toBeNull();
    expect(expandedCanvasBox!.width).toBeGreaterThan(initialCanvasBox!.width + 200);

    // Switch to Lineage view while editor is hidden to verify ELK-routed edges render cleanly
    await page.getByTestId('view-lineage').click();
    await expect(page.getByTestId('lineage-table').first()).toBeVisible({ timeout: 8000 });
    await expect(page.locator('.react-flow__edge-path').first()).toBeAttached();
    expect(await page.locator('.react-flow__edge-path').count()).toBeGreaterThan(0);
    await page.waitForTimeout(300);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '17-editor-collapsed-lineage-fullscreen.png'),
      fullPage: false,
    });

    // Restore SQL Editor via Ctrl+B keyboard shortcut
    await page.keyboard.press('Control+b');
    await expect(editorPane).toBeVisible();
    await expect(toggleBtn).toHaveAttribute('aria-pressed', 'true');
  });

  test('18 - Export PNG and SVG capture full diagram cleanly and reset loading state', async ({
    page,
  }, testInfo) => {
    await loadProcedureSql(page);
    const exportBtn = page.getByTestId('btn-export-menu');

    // Export SVG in Execution Flow view
    await exportBtn.click();
    const [flowSvgDl] = await Promise.all([
      page.waitForEvent('download', { timeout: 20000 }),
      page.getByTestId('export-svg').click(),
    ]);
    const flowSvgPath = testInfo.outputPath(flowSvgDl.suggestedFilename());
    await flowSvgDl.saveAs(flowSvgPath);
    const flowSvgText = fs.readFileSync(flowSvgPath, 'utf-8');
    expect(flowSvgText.startsWith('<svg')).toBe(true);
    expect(flowSvgText.length).toBeLessThan(1_000_000);
    expect(flowSvgText).toContain('co_employees');
    expect(flowSvgText).toContain('.react-flow__node');
    expect(flowSvgText).toContain('bg-slate-900');
    await expect(exportBtn).toHaveAttribute('aria-busy', 'false');
    await expect(page.getByTestId('export-error')).toHaveCount(0);

    // Export PNG in Lineage view
    await page.getByTestId('view-lineage').click();
    await expect(page.getByTestId('lineage-table').first()).toBeVisible({ timeout: 8000 });
    await page.waitForTimeout(300);

    await exportBtn.click();
    const [linPngDl] = await Promise.all([
      page.waitForEvent('download', { timeout: 20000 }),
      page.getByTestId('export-png').click(),
    ]);
    const linPngPath = testInfo.outputPath(linPngDl.suggestedFilename());
    await linPngDl.saveAs(linPngPath);
    const pngBytes = fs.readFileSync(linPngPath);
    expect(pngBytes.slice(0, 8).toString('hex')).toBe('89504e470d0a1a0a');
    expect(pngBytes.length).toBeGreaterThan(20_000);
    await expect(exportBtn).toHaveAttribute('aria-busy', 'false');
    await expect(page.getByTestId('export-error')).toHaveCount(0);
  });

  test('19 - Execution Flow routes False-to-End bypass outside nodes and switches layout modes', async ({
    page,
  }) => {
    const bypassSql = `CREATE PROCEDURE [dbo].[P_Batch_Bypass]
AS
BEGIN
    IF EXISTS (SELECT 1 FROM dbo.t_stage WHERE status = 0)
    BEGIN
        INSERT INTO dbo.t_out1 (id) SELECT id FROM dbo.t_stage;
        INSERT INTO dbo.t_out2 (id) SELECT id FROM dbo.t_stage;
        INSERT INTO dbo.t_out3 (id) SELECT id FROM dbo.t_stage;
        INSERT INTO dbo.t_out4 (id) SELECT id FROM dbo.t_stage;
        UPDATE dbo.t_out5 SET ok = 1;
        UPDATE dbo.t_out6 SET ok = 1;
        UPDATE dbo.t_out7 SET ok = 1;
        DELETE FROM dbo.t_stage WHERE status = 0;
    END
END;`;

    await page.goto('/');
    await setWorkspaceTabs(page, [
      { fileId: 'tab-bypass', fileName: 'P_Batch_Bypass.sql', dialect: 'tsql', sql: bypassSql },
    ]);
    await expect(page.getByTestId('flow-node').first()).toBeVisible({ timeout: 10000 });
    await expect(page.getByTestId('flow-group').first()).toBeVisible();
    await page.waitForTimeout(450);

    await expect(page.getByTestId('flow-layout-vertical')).toHaveAttribute('aria-pressed', 'true');

    const measureBypass = () =>
      page.evaluate(() => {
        const grpEl = document.querySelector('[data-testid="flow-group"]')?.closest('.react-flow__node') as HTMLElement;
        const m = grpEl.style.transform.match(/translate\(([-\d.]+)px,\s*([-\d.]+)px\)/);
        const gx = m ? parseFloat(m[1]) : 0;
        const gy = m ? parseFloat(m[2]) : 0;
        const gw = parseFloat(grpEl.style.width);
        const gh = parseFloat(grpEl.style.height);
        const redEdge = Array.from(document.querySelectorAll<SVGGeometryElement>('.react-flow__edge-path')).find((p) => {
          const s = (p.getAttribute('style') || '').toLowerCase();
          return s.includes('244, 63, 94') || s.includes('#f43f5e');
        });
        const eb = redEdge?.getBBox();
        const dAttr = redEdge?.getAttribute('d') ?? '';
        const tokens = dAttr.match(/[MLQ]|-?[\d.]+(?:e[+-]?\d+)?/gi) ?? [];
        let curX = 0;
        let curY = 0;
        let hasDiagonal = false;
        let i = 0;
        while (i < tokens.length) {
          const cmd = tokens[i++];
          if (cmd === 'M') {
            curX = parseFloat(tokens[i++]);
            curY = parseFloat(tokens[i++]);
          } else if (cmd === 'L') {
            const nx = parseFloat(tokens[i++]);
            const ny = parseFloat(tokens[i++]);
            if (Math.abs(nx - curX) >= 1.5 && Math.abs(ny - curY) >= 1.5) {
              hasDiagonal = true;
            }
            curX = nx;
            curY = ny;
          } else if (cmd === 'Q') {
            i += 2;
            curX = parseFloat(tokens[i++]);
            curY = parseFloat(tokens[i++]);
          }
        }
        return {
          gw,
          gh,
          groupRight: gx + gw,
          groupBottom: gy + gh,
          edgeRight: eb ? eb.x + eb.width : 0,
          edgeBottom: eb ? eb.y + eb.height : 0,
          hasDiagonal,
          edgeCount: redEdge ? 1 : 0,
        };
      });

    // Measure vertical group size and verify False edge routes orthogonally right outside the group box
    const vertMetrics = await measureBypass();
    expect(vertMetrics.edgeCount).toBe(1);
    expect(vertMetrics.edgeRight).toBeGreaterThan(vertMetrics.groupRight + 20);
    expect(vertMetrics.hasDiagonal).toBe(false);

    // Switch to Compact Multi-Column Snake Grid layout
    await page.getByTestId('flow-layout-compact').click();
    await expect(page.getByTestId('flow-layout-compact')).toHaveAttribute('aria-pressed', 'true');
    await page.waitForTimeout(450);

    const compactMetrics = await measureBypass();
    expect(compactMetrics.edgeCount).toBe(1);
    expect(compactMetrics.gw).toBeGreaterThan(vertMetrics.gw + 150);
    expect(compactMetrics.gh).toBeLessThan(vertMetrics.gh - 150);
    expect(compactMetrics.edgeRight).toBeGreaterThan(compactMetrics.groupRight + 20);
    expect(compactMetrics.hasDiagonal).toBe(false);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '19-flow-compact-grid-and-bypass.png'),
      fullPage: false,
    });

    // Switch to Horizontal Left-to-Right layout
    await page.getByTestId('flow-layout-horizontal').click();
    await expect(page.getByTestId('flow-layout-horizontal')).toHaveAttribute('aria-pressed', 'true');
    await page.waitForTimeout(450);

    const startBox = await page.locator('[data-testid="flow-node"][data-node-kind="start"]').first().boundingBox();
    const endBox = await page.locator('[data-testid="flow-node"][data-node-kind="end"]').first().boundingBox();
    expect(startBox).not.toBeNull();
    expect(endBox).not.toBeNull();
    expect(startBox!.x).toBeLessThan(endBox!.x);

    const horizMetrics = await measureBypass();
    expect(horizMetrics.edgeCount).toBe(1);
    expect(horizMetrics.edgeBottom).toBeGreaterThan(horizMetrics.groupBottom + 20);
    expect(horizMetrics.hasDiagonal).toBe(false);
  });

  test('20 - DML Joins support Statement Selector, Flow-to-Joins deep link, and target context', async ({
    page,
  }) => {
    const dmlJoinsSql = `CREATE PROCEDURE dbo.P_DmlJoinsDemo
AS
BEGIN
    INSERT INTO dbo.target_summary (emp_id, supv_lvl_id, dept_name)
    SELECT a.emp_id, sub.supv_lvl_id, dept.descr
    FROM dbo.emp_jobs a
    LEFT JOIN (
        SELECT emp_id, supv_lvl_id FROM dbo.emp_supervisors
    ) sub ON a.emp_id = sub.emp_id
    LEFT JOIN dbo.org_units dept ON a.dept_id = dept.dept_id;

    UPDATE A
    SET A.status = B.status,
        A.dept_name = dept.descr
    FROM dbo.co_employees A
    INNER JOIN dbo.co_tempemployees B ON A.emp_id = B.emp_id
    LEFT JOIN dbo.org_units dept ON A.dept_id = dept.dept_id;

    DELETE A
    FROM dbo.co_employees A
    INNER JOIN dbo.staging_resign B ON A.emp_id = B.emp_id;
END;`;

    await page.goto('/');
    await setWorkspaceTabs(page, [
      { fileId: 'tab-dml-joins', fileName: 'P_DmlJoinsDemo.sql', dialect: 'tsql', sql: dmlJoinsSql },
    ]);
    await expect(page.getByTestId('flow-node').first()).toBeVisible({ timeout: 10000 });
    await page.waitForTimeout(350);

    // Click INSERT node in Flow and jump directly to Joins filtered to that statement
    await page.locator('[data-testid="flow-node"][data-node-kind="insert"]').first().click();
    const viewJoinsBtn = page.getByTestId('btn-inspect-node-joins');
    await expect(viewJoinsBtn).toBeVisible();
    await viewJoinsBtn.click();
    await page.waitForTimeout(450);

    // Must show Statement Selector selected on INSERT, INSERT TARGET output card, and derived-table join
    const branchSelect = page.getByTestId('join-branch-select');
    await expect(branchSelect).toBeVisible();
    await expect(page.locator('[data-testid="join-view-output"][data-operation-kind="insert"]')).toBeVisible();
    await expect(page.locator('[data-testid="join-table"][data-table-name="emp_supervisors"]')).toBeVisible();

    // Switch Statement Selector to UPDATE and verify zero phantom "A" table + UPD TARGET badge + UPDATE SET card
    const updateVal = await branchSelect.locator('option', { hasText: 'UPDATE co_employees' }).getAttribute('value');
    expect(updateVal).toBeTruthy();
    await branchSelect.selectOption(updateVal!);
    await page.waitForTimeout(450);

    await expect(page.locator('[data-testid="join-table"][data-table-name="A"]')).toHaveCount(0);
    await expect(page.locator('[data-testid="join-table"][data-table-name="co_employees"] [data-testid="join-dml-badge"]')).toContainText('UPD TARGET');
    await expect(page.locator('[data-testid="join-view-output"][data-operation-kind="update"]')).toBeVisible();
    expect(await page.locator('[data-testid="join-view-output"] [data-handleid^="proj-in-"]').count()).toBeGreaterThanOrEqual(2);

    // Verify rendered edge labels do not overlap one another
    const hasLabelOverlap = await page.evaluate(() => {
      const els = Array.from(document.querySelectorAll('.react-flow__edgelabel-renderer > div'));
      const boxes = els.map((el) => el.getBoundingClientRect()).filter((r) => r.width > 0 && r.height > 0);
      for (let i = 0; i < boxes.length; i++) {
        for (let j = i + 1; j < boxes.length; j++) {
          const a = boxes[i];
          const b = boxes[j];
          if (a.left < b.right - 1 && a.right > b.left + 1 && a.top < b.bottom - 1 && a.bottom > b.top + 1) {
            return true;
          }
        }
      }
      return false;
    });
    expect(hasLabelOverlap).toBe(false);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '20-dml-joins-statement-selector.png'),
      fullPage: false,
    });

    // Switch Statement Selector to DELETE and verify DEL TARGET badge on co_employees
    const deleteVal = await branchSelect.locator('option', { hasText: 'DELETE co_employees' }).getAttribute('value');
    expect(deleteVal).toBeTruthy();
    await branchSelect.selectOption(deleteVal!);
    await page.waitForTimeout(400);

    await expect(page.locator('[data-testid="join-table"][data-table-name="co_employees"] [data-testid="join-dml-badge"]')).toContainText('DEL TARGET');
  });

  test('21 - Standalone PostgreSQL CTE pipeline renders Flow DAG, CTE Lineage & per-CTE Joins', async ({
    page,
  }) => {
    const pgCteSql = `with inner_data as (
  select distinct
    e.plant,
    e.packingno as asn,
    e.exportno,
    a.hawb,
    case when e.plant = ANY(string_to_array(lac.configvalue , ',')) and efc.newforwarder is not null then ec1.abbreviatename else ec.abbreviatename end as fwdname
  from lmdn e
  left join eppackhead c
    on c.plant = e.plant and c.packingno = e.packingno and coalesce(c.exportno,'*') = coalesce(e.exportno,'*')
  left join epexport a
    on a.plant = c.plant and a.exportno = c.exportno
  left join epforwarderchangelog efc on efc.plant = e.plant and efc.dn = e.dn
  left join lmcontact ec on e.forwarder = ec.code and ec."type" = '2'
  left join lmcontact ec1 on efc.newforwarder = ec1.code and ec1."type" = '2'
  left join lmapconfig lac on lac.configkey = 'ROSA_PLANT'
),
main_data as (
  select plant, asn, exportno, (string_agg(fwdname, ',' order by fwdname)::varchar) as fwdname
  from inner_data
  group by plant, asn, exportno
),
pack_by_dim as (
  select a.plant, a.packingno, a.length || '*' || a.width as dim, count(distinct a.seq) as num, sum(coalesce(b.shipqty, 0)) as qty
  from (select * from eppackingpackage where tier = 1) a
  join (
    select plant, packingno, seq, parentseq, sum(shipqty) as shipqty
    from eppackingpackage
    where tier = 2
    group by plant, packingno, seq, parentseq
  ) b on a.plant = b.plant and a.packingno = b.packingno and a.seq = b.parentseq
  group by a.plant, a.packingno, a.seq, a.length, a.width
),
pack_info as (
  select plant, packingno, string_agg(dim || '*' || num::text, E'\\r\\n' order by dim) as dim, sum(qty) as qty
  from pack_by_dim
  group by plant, packingno
),
rawdata as (
  select
    row_number() over (order by m.exportno, m.asn) as row_num,
    m.plant,
    m.asn,
    coalesce(pi.qty, 0) as qty,
    array_to_string(array(select distinct v from unnest(string_to_array(m.fwdname, ',')) as v order by v), ',') as fwdname
  from main_data m
  left join pack_info pi on m.plant = pi.plant and m.asn = pi.packingno
)
select row_num, plant, asn, qty, fwdname
from rawdata
where asn is not null`;

    await page.goto('/');
    await setWorkspaceTabs(page, [
      { fileId: 'tab-pg-cte', fileName: 'postgre_cte_block.sql', dialect: 'tsql', sql: pgCteSql },
    ]);
    await expect(page.getByTestId('btn-detect-dialect')).toBeVisible({ timeout: 10000 });

    // Click Auto dialect detection -> switches to PostgreSQL and parses 5 CTEs + Final SELECT cleanly
    await page.getByTestId('btn-detect-dialect').click();
    await expect(page.getByTestId('dialect-select')).toHaveValue('pgsql', { timeout: 10000 });
    await expect(page.getByTestId('diagnostics-banner')).toHaveCount(0);

    await expect(page.locator('[data-testid="flow-node"]', { hasText: 'CTE inner_data' })).toBeVisible({ timeout: 15000 });
    await expect(page.locator('[data-testid="flow-node"]', { hasText: 'CTE main_data' })).toBeVisible();
    await expect(page.locator('[data-testid="flow-node"]', { hasText: 'CTE pack_by_dim' })).toBeVisible();
    await expect(page.locator('[data-testid="flow-node"]', { hasText: 'CTE rawdata' })).toBeVisible();
    await expect(page.locator('[data-testid="flow-node"]', { hasText: 'Final SELECT' })).toBeVisible();
    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(350);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '21-pgsql-cte-flow.png'),
      fullPage: false,
    });

    // Switch to Lineage -> verifies CTE Pipeline cluster & CTE badges, and NO phantom 'unnest' table
    await page.getByTestId('view-lineage').click();
    await expect(page.locator('[data-testid="lineage-cluster"][data-cluster-name="CTE Pipeline"]')).toBeVisible({ timeout: 15000 });
    await expect(page.locator('[data-testid="lineage-table"] [data-testid="cte-badge"]').first()).toBeVisible();
    await expect(page.locator('[data-testid="lineage-table"][data-table-name="unnest"]')).toHaveCount(0);
    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(350);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '21-pgsql-cte-lineage.png'),
      fullPage: false,
    });

    // Back to Flow -> select CTE rawdata -> click View Joins -> verifies CTE cards + CTE OUTPUT
    await page.getByTestId('view-execution').click();
    await expect(page.locator('[data-testid="flow-node"]', { hasText: 'CTE rawdata' })).toBeVisible({ timeout: 10000 });
    await page.locator('[data-testid="flow-node"]', { hasText: 'CTE rawdata' }).first().click();
    await page.getByTestId('btn-inspect-node-joins').click();
    await page.waitForTimeout(450);

    await expect(page.locator('[data-testid="join-table"][data-table-name="main_data"] [data-testid="join-cte-badge"]')).toBeVisible({ timeout: 15000 });
    await expect(page.locator('[data-testid="join-view-output"][data-operation-kind="cte"]')).toBeVisible();

    // Switch Joins selector to CTE pack_by_dim -> verify self-join renders 2 cards of eppackingpackage
    const branchSelect = page.getByTestId('join-branch-select');
    const packVal = await branchSelect.locator('option', { hasText: 'CTE pack_by_dim' }).getAttribute('value');
    expect(packVal).toBeTruthy();
    await branchSelect.selectOption(packVal!);
    await page.waitForTimeout(450);

    await expect(page.locator('[data-testid="join-table"][data-table-name="eppackingpackage"]')).toHaveCount(2);
    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(350);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '21-pgsql-cte-joins.png'),
      fullPage: false,
    });

    // Switch back to All CTEs -> verify grouped CTE containers + per-CTE CTE OUTPUT cards + Final SELECT card
    await branchSelect.selectOption('');
    await page.waitForTimeout(500);

    await expect(page.locator('[data-testid="join-cte-group"]')).toHaveCount(3);
    await expect(page.locator('[data-testid="join-cte-group"][data-cte-name="inner_data"]')).toBeVisible();
    await expect(page.locator('[data-testid="join-cte-group"][data-cte-name="pack_by_dim"]')).toBeVisible();
    await expect(page.locator('[data-testid="join-cte-group"][data-cte-name="rawdata"]')).toBeVisible();
    await expect(page.locator('[data-testid="join-view-output"][data-operation-kind="cte"]')).toHaveCount(3);
    await expect(page.locator('[data-testid="join-view-output"][data-operation-kind="select"]')).toContainText('Final SELECT');
    await expect(page.getByTestId('btn-view-projection')).toContainText('SELECT: Final SELECT');

    await page.getByTestId('btn-fit-view').click();
    await page.waitForTimeout(400);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '21-pgsql-cte-joins-all.png'),
      fullPage: false,
    });

    // Clicking Focus inside a CTE group header filters straight into that CTE
    await page.locator('[data-testid="join-cte-group"][data-cte-name="rawdata"] [data-testid="btn-focus-cte-group"]').click();
    await page.waitForTimeout(400);
    await expect(page.locator('[data-testid="join-cte-group"]')).toHaveCount(0);
    await expect(page.locator('[data-testid="join-table"][data-table-name="main_data"]')).toBeVisible();
  });
});
