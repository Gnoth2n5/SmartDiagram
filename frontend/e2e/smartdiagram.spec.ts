import { expect, test, type Page } from '@playwright/test';
import path from 'node:path';

const SCREENSHOTS_DIR = path.resolve(import.meta.dirname, 'screenshots');

async function loadProcedureSample(page: Page) {
  await page.goto('/');
  await expect(page.getByTestId('btn-load-sample')).toBeVisible();
  await page.getByTestId('btn-load-sample').click();
  await expect(page.getByTestId('active-object-name')).toContainText('P_EmpSyn_new_v250625', {
    timeout: 15000,
  });
  await expect(page.getByTestId('flow-node').first()).toBeVisible({ timeout: 15000 });
  // Give React Flow fitView animation a short moment to settle
  await page.waitForTimeout(450);
}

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

test.describe('SmartDiagram E2E', () => {
  test('01 - Load real procedure.sql and render execution flow overview', async ({ page }) => {
    await loadProcedureSample(page);

    await expect(page.getByTestId('diagnostics-banner')).toHaveCount(0);
    const nodeCount = await page.getByTestId('flow-node').count();
    expect(nodeCount).toBeGreaterThanOrEqual(20);

    const groupCount = await page.getByTestId('flow-group').count();
    expect(groupCount).toBeGreaterThanOrEqual(2);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '01-sample-procedure-overview.png'),
      fullPage: false,
    });
  });

  test('02 - Click node opens Inspector and highlights line in Monaco', async ({ page }) => {
    await loadProcedureSample(page);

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
  });

  test('03 - Collapse group and toggle noise filters without breaking flow', async ({ page }) => {
    await loadProcedureSample(page);

    const initialNodes = await page.getByTestId('flow-node').count();

    // Collapse the first group
    const toggleBtn = page.getByTestId('toggle-group').first();
    await expect(toggleBtn).toBeVisible();
    await toggleBtn.click({ force: true });
    await page.waitForTimeout(350);

    const afterCollapseNodes = await page.getByTestId('flow-node').count();
    expect(afterCollapseNodes).toBeLessThan(initialNodes);
    await expect(page.locator('[data-testid="flow-group"][data-collapsed="true"]').first()).toBeVisible();

    // Toggle PRINT filter ON -> count increases, then OFF -> count returns
    const printFilter = page.getByTestId('filter-print');
    await printFilter.click();
    await page.waitForTimeout(350);
    const withPrintNodes = await page.getByTestId('flow-node').count();
    expect(withPrintNodes).toBeGreaterThan(afterCollapseNodes);

    await printFilter.click();
    await page.waitForTimeout(350);
    const backNodes = await page.getByTestId('flow-node').count();
    expect(backNodes).toBe(afterCollapseNodes);

    await page.screenshot({
      path: path.join(SCREENSHOTS_DIR, '03-group-collapsed-and-filters.png'),
      fullPage: false,
    });
  });

  test('04 - Focus mode by Linked Server highlights matching nodes and dims others', async ({ page }) => {
    await loadProcedureSample(page);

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
    await expect(page.getByTestId('flow-node').first()).toBeVisible();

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
    await expect(page.getByTestId('flow-node').first()).toBeVisible();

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
    await loadProcedureSample(page);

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
    await page.getByTestId('btn-load-workspace-sample').click();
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
    await page.getByTestId('btn-load-workspace-sample').click();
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
    await loadProcedureSample(page);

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
    await expect(page.getByTestId('flow-node').first()).toBeVisible();

    await page.getByTestId('dialect-select').selectOption('pgsql');
    await page.getByTestId('btn-load-dialect-preset').click();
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
    await expect(page.getByTestId('flow-node').first()).toBeVisible();

    // First verify MySQL preset
    await page.getByTestId('dialect-select').selectOption('mysql');
    await page.getByTestId('btn-load-dialect-preset').click();
    await page.waitForTimeout(550);
    await expect(page.getByTestId('diagnostics-banner')).toHaveCount(0);
    await expect(page.getByTestId('active-object-name')).toContainText('sp_reconcile_orders');
    await expect(page.locator('[data-testid="flow-group"][data-group-kind="catchBlock"]')).toBeVisible();

    // Then switch to Oracle preset & capture screenshot
    await page.getByTestId('dialect-select').selectOption('oracle');
    await page.getByTestId('btn-load-dialect-preset').click();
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
});
