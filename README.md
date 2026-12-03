# SmartDiagram

**SmartDiagram** là ứng dụng web chạy cục bộ (**local / 100% offline-first**) giúp biến các đoạn **SQL, Stored Procedure, Trigger, Function/Package hoặc batch SQL** thành sơ đồ trực quan gồm **Execution Flow (luồng thực thi)** và **Data Lineage (luồng dữ liệu giữa các bảng & server)** — phục vụ đọc hiểu, rà soát logic và phân tích tác động mà **không gửi mã nguồn SQL ra ngoài**.

---

## Tính năng chính

- **Hai chế độ xem song song (Dual View)**:
  - **Execution Flow**: dựng Control-Flow Graph (CFG) chính xác cho các cấu trúc `IF / ELSE IF / ELSE`, `WHILE / FOR / REPEAT / LOOP`, `BREAK / CONTINUE / EXIT / LEAVE`, `BEGIN TRY ... BEGIN CATCH` / `EXCEPTION`, `TRANSACTION` (`BEGIN / COMMIT / ROLLBACK`), `RETURN / THROW / RAISE`, `EXEC / CALL`, Dynamic SQL và các khối code đang bị comment (`/* ... */`).
  - **Data Lineage**: gom nhóm bảng theo **Local DB**, **Temp Tables**, **Virtual Tables** (`INSERTED` / `DELETED` / `NEW` / `OLD`) và **Linked Server / External DB / DBLink**, kèm nhãn thao tác **R** (Read), **I** (Insert), **U** (Update), **D** (Delete).
- **Đồng bộ 2 chiều với Monaco Editor & Inspector**:
  - Click vào bất kỳ node hoặc cạnh nào trên sơ đồ để mở **Inspector Panel** (Comment ngay phía trên câu lệnh, bảng đích, danh sách bảng đọc/ghi, điều kiện `JOIN` / `WHERE`, tham số `EXEC`, cảnh báo Dynamic SQL) và tự động cuộn + tô sáng dòng tương ứng trong trình soạn thảo SQL.
  - Bật **Sync** để click dòng lệnh trong Monaco Editor và chọn node tương ứng trên sơ đồ.
- **Lọc nhiễu & Tập trung phân tích**:
  - Bật/tắt nhanh các lệnh phụ (`PRINT`, `SET`, `WAITFOR`, `DECLARE`, `Commented`) mà vẫn nối thẳng luồng chạy không bị đứt cạnh.
  - **Collapse / Expand** từng khối hoặc toàn bộ khối lồng nhau (`IF`, `WHILE`, `TRY/CATCH`).
  - **Focus Mode**: chọn một bảng hoặc Linked Server để làm nổi bật mọi bước liên quan và làm mờ phần còn lại.
- **Workspace nhiều tab & Liên kết liên đối tượng (Cross-Object Linker)**:
  - Quản lý nhiều file/tab SQL đồng thời và tự động lưu bền vững trên trình duyệt bằng **IndexedDB**.
  - Tự động phát hiện lời gọi `EXEC` / `CALL` giữa các tab và **Trigger** gắn trên bảng đích; hỗ trợ cả **Inline Expand** (mở rộng luồng procedure con ngay bên trong sơ đồ cha) lẫn **Drill-down + Breadcrumb** (nhảy sang tab con và quay lại đúng node cũ).
- **Hỗ trợ đa hệ quản trị qua kiến trúc plugin `ISqlParser`**:
  - **T-SQL (SQL Server)**: phân tích bằng AST chính thống `Microsoft.SqlServer.TransactSql.ScriptDom` (`TSql170Parser`).
  - **PostgreSQL (PL/pgSQL)**: hỗ trợ block `$$ ... $$`, `ELSIF`, `FOR ... LOOP`, `EXIT WHEN`, `EXCEPTION`, `CALL`, Trigger (`NEW`/`OLD`).
  - **MySQL**: hỗ trợ `DELIMITER`, `ELSEIF`, `REPEAT ... UNTIL`, `DECLARE ... HANDLER`, `LEAVE` / `ITERATE`, `ON DUPLICATE KEY UPDATE`.
  - **Oracle (PL/SQL)**: hỗ trợ `PACKAGE BODY`, `MERGE INTO`, `@DBLINK`, `EXECUTE IMMEDIATE` (cảnh báo Dynamic SQL), `EXCEPTION WHEN`, Trigger (`:NEW` / `:OLD`).
  - Hỗ trợ nút **Auto** tự nhận diện dialect SQL.
- **Xuất tài liệu & Chia sẻ Workspace**:
  - Xuất ảnh **PNG**, **SVG**, mã nguồn **Mermaid (`.mmd`)**, báo cáo **CRUD Impact Matrix Markdown (`.md`)** và sao lưu/nạp lại toàn bộ **Workspace JSON (`.json`)**.

---

## Ảnh chụp màn hình

### 1. Execution Flow + Inspector & đồng bộ dòng SQL
> Phân tích cấu trúc `TRY / CATCH`, `IF / ELSE`, `WHILE / BREAK`, `EXEC`, đồng bộ dòng highlight trong Monaco Editor và hiển thị chi tiết câu lệnh ở Inspector.

![Execution Flow và Inspector](docs/screenshots/execution-flow-inspector.png)

### 2. Multi-file Workspace & Inline Expand lời gọi `EXEC`
> Mở rộng trực tiếp luồng xử lý của Stored Procedure con ngay trong sơ đồ cha (hoặc bấm **Open** để drill-down sang tab con kèm thanh Breadcrumb).

![Multi-file Inline Expand](docs/screenshots/multi-file-inline-expand.png)

### 3. Data Lineage theo Local DB & Linked Servers
> Gom cụm bảng theo Local DB / Linked Server, hiển thị hướng chảy dữ liệu và tổng hợp các bước chạm vào từng bảng.

![Data Lineage](docs/screenshots/data-lineage.png)

### 4. Plugin đa hệ quản trị (PostgreSQL & Oracle PL/SQL)
> Chuyển đổi linh hoạt giữa các dialect qua cùng một Canonical Flow Graph IR.

![PostgreSQL PL/pgSQL Flow](docs/screenshots/postgresql-flow.png)

![Oracle PL/SQL Flow](docs/screenshots/oracle-plsql-flow.png)

### 5. Xuất Mermaid & CRUD Matrix Markdown
> Xem trước, copy hoặc tải xuống sơ đồ dạng Mermaid `.mmd` và bảng ma trận tác động `.md`.

![Export Mermaid và CRUD Matrix](docs/screenshots/export-mermaid.png)

---

## Công nghệ sử dụng

- **Backend**:
  - `.NET 10` / `ASP.NET Core Minimal API` (`SmartDiagram.Api`)
  - `SmartDiagram.Core`: Canonical Flow Graph IR (`FlowNode`, `FlowEdge`, `FlowGroup`, `TableReference`, `DataLineageGraph`), `SqlParserRegistry`, `DataLineageBuilder`, `CrossObjectLinker`
  - `Microsoft.SqlServer.TransactSql.ScriptDom` cho T-SQL + bộ plugin tokenizer/parser cho PostgreSQL, MySQL, Oracle
- **Frontend**:
  - `React 19`, `TypeScript`, `Vite`, `Tailwind CSS`
  - `Monaco Editor` (đóng gói offline hoàn toàn, không phụ thuộc CDN)
  - `@xyflow/react` (React Flow) + `ELKjs` chạy trong Web Worker cho auto-layout phân tầng & compound groups
  - `Zustand` + `idb` (IndexedDB) + `html-to-image`

---

## Cấu trúc thư mục

```text
SmartDiagram/
├── backend/
│   ├── SmartDiagram.Core/      # IR models, T-SQL & multi-dialect parsers, Lineage & Cross-Object Linker
│   ├── SmartDiagram.Api/       # ASP.NET Core host (REST API + serve React SPA từ wwwroot)
│   └── SmartDiagram.Tests/     # Kiểm thử đơn vị & tích hợp (xUnit)
├── frontend/
│   ├── src/                    # Ứng dụng React, Zustand store, ELK layout, custom nodes, export
│   └── e2e/                    # Kiểm thử E2E bằng Playwright
├── docs/
│   └── screenshots/            # Ảnh chụp giao diện minh họa
└── SmartDiagram.slnx
```

---

## Hướng dẫn chạy cục bộ

### Yêu cầu môi trường
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [Node.js](https://nodejs.org/) (>= 20) và [pnpm](https://pnpm.io/)

### Cách 1: Chạy chế độ phát triển (Hot Reload)

Mở 2 terminal:

```bash
# Terminal 1: Chạy Backend API
dotnet run --project backend/SmartDiagram.Api
```

```bash
# Terminal 2: Cài dependencies và chạy Frontend Vite dev server (http://localhost:5173)
cd frontend
pnpm install
pnpm dev
```

### Cách 2: Build gộp 1 ứng dụng duy nhất (Production local)

Frontend sẽ được build trực tiếp vào `backend/SmartDiagram.Api/wwwroot` để ASP.NET Core phục vụ cả UI lẫn API trên cùng một địa chỉ:

```bash
cd frontend
pnpm install
pnpm run build
cd ..
dotnet run --project backend/SmartDiagram.Api
```

---

## Kiểm thử

```bash
# Kiểm thử Backend (xUnit)
dotnet test SmartDiagram.slnx

# Kiểm thử Frontend unit test (Vitest)
cd frontend && pnpm test

# Kiểm thử E2E toàn luồng (Playwright)
cd frontend && pnpm run test:e2e
```
