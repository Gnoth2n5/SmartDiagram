export const DIALECT_LABELS: Record<string, string> = {
  tsql: 'T-SQL (SQL Server)',
  pgsql: 'PostgreSQL (PL/pgSQL)',
  mysql: 'MySQL (Routines)',
  oracle: 'Oracle (PL/SQL)',
};

export const DIALECT_PRESET_SQL: Record<string, { fileName: string; sql: string }> = {
  pgsql: {
    fileName: 'sync_employees_pg.sql',
    sql: `CREATE OR REPLACE PROCEDURE public.sync_employees(p_batch_id INT)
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
$$;`,
  },
  mysql: {
    fileName: 'reconcile_orders_mysql.sql',
    sql: `DELIMITER //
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
DELIMITER ;`,
  },
  oracle: {
    fileName: 'pkg_hr_sync_oracle.sql',
    sql: `CREATE OR REPLACE PACKAGE BODY PKG_HR_SYNC IS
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
/`,
  },
};
