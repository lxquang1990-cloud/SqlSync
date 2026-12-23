"""
Sinh 2 database ERP để test SqlSync với FK / index / stored procedure phức tạp.
  erp_src.sql  -> ErpSrc (phiên bản mới, instance 1)
  erp_tgt.sql  -> ErpTgt (phiên bản cũ + dữ liệu lệch, instance 2)
"""
import os
HERE = os.path.dirname(os.path.abspath(__file__))

def header(db):
    return f"""
IF DB_ID('{db}') IS NOT NULL BEGIN ALTER DATABASE [{db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{db}]; END
GO
CREATE DATABASE [{db}];
GO
USE [{db}];
GO
SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON; SET CONCAT_NULL_YIELDS_NULL ON; SET NUMERIC_ROUNDABORT OFF;
GO
CREATE SCHEMA hr;
GO
CREATE SCHEMA inv;
GO
CREATE SCHEMA sales;
GO
"""

# ============================================================== SOURCE (phiên bản mới)
SRC_SCHEMA = """
-- ---------- HR: FK tự tham chiếu + FK vòng (Department <-> Employee)
CREATE TABLE hr.Department(
  DeptId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Department PRIMARY KEY,
  Code varchar(10) NOT NULL CONSTRAINT UQ_Dept_Code UNIQUE,
  Name nvarchar(100) NOT NULL,
  ParentDeptId int NULL CONSTRAINT FK_Dept_Parent REFERENCES hr.Department(DeptId),
  ManagerEmpId int NULL
);
CREATE TABLE hr.Employee(
  EmpId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Employee PRIMARY KEY,
  EmpCode varchar(20) NOT NULL,
  FullName nvarchar(150) NOT NULL,
  Email varchar(200) NULL,
  DeptId int NOT NULL CONSTRAINT FK_Emp_Dept REFERENCES hr.Department(DeptId),
  ManagerId int NULL CONSTRAINT FK_Emp_Manager REFERENCES hr.Employee(EmpId),
  HireDate date NOT NULL,
  Salary decimal(18,2) NOT NULL CONSTRAINT CK_Emp_Salary CHECK (Salary >= 0),
  IsActive bit NOT NULL CONSTRAINT DF_Emp_IsActive DEFAULT (1)
);
ALTER TABLE hr.Department ADD CONSTRAINT FK_Dept_Manager FOREIGN KEY (ManagerEmpId) REFERENCES hr.Employee(EmpId);
CREATE UNIQUE INDEX UX_Emp_Code ON hr.Employee(EmpCode);
CREATE UNIQUE INDEX UX_Emp_Email ON hr.Employee(Email) WHERE Email IS NOT NULL;
CREATE INDEX IX_Emp_Dept ON hr.Employee(DeptId, HireDate DESC) INCLUDE (FullName, Salary);
CREATE INDEX IX_Emp_Manager ON hr.Employee(ManagerId);

-- ---------- INV: PK NONCLUSTERED + clustered index riêng, computed column có index, columnstore, cascade
CREATE TABLE inv.Category(
  CategoryId int NOT NULL CONSTRAINT PK_Category PRIMARY KEY,
  Name nvarchar(100) NOT NULL,
  ParentId int NULL CONSTRAINT FK_Category_Parent REFERENCES inv.Category(CategoryId)
);
CREATE TABLE inv.Product(
  ProductId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Product PRIMARY KEY NONCLUSTERED,
  Sku varchar(30) NOT NULL,
  Name nvarchar(200) NOT NULL,
  CategoryId int NOT NULL CONSTRAINT FK_Product_Category REFERENCES inv.Category(CategoryId),
  Price decimal(18,2) NOT NULL,
  Cost decimal(18,2) NOT NULL,
  Margin AS (Price - Cost) PERSISTED,
  CreatedAt datetime2(3) NOT NULL CONSTRAINT DF_Product_CreatedAt DEFAULT (sysutcdatetime())
);
CREATE UNIQUE CLUSTERED INDEX CX_Product_Sku ON inv.Product(Sku);
CREATE INDEX IX_Product_Category ON inv.Product(CategoryId) INCLUDE (Price);
CREATE INDEX IX_Product_Margin ON inv.Product(Margin);
CREATE TABLE inv.Warehouse(WhCode char(4) NOT NULL CONSTRAINT PK_Warehouse PRIMARY KEY, Name nvarchar(100) NOT NULL);
CREATE TABLE inv.Stock(
  WhCode char(4) NOT NULL,
  ProductId int NOT NULL,
  Qty int NOT NULL CONSTRAINT CK_Stock_Qty CHECK (Qty >= 0),
  CONSTRAINT PK_Stock PRIMARY KEY (WhCode, ProductId),
  CONSTRAINT FK_Stock_Wh FOREIGN KEY (WhCode) REFERENCES inv.Warehouse(WhCode) ON UPDATE CASCADE,
  CONSTRAINT FK_Stock_Product FOREIGN KEY (ProductId) REFERENCES inv.Product(ProductId) ON DELETE CASCADE
);
CREATE NONCLUSTERED COLUMNSTORE INDEX NCCI_Stock ON inv.Stock(WhCode, ProductId, Qty);

-- ---------- SALES: FK SET NULL, FK tới UNIQUE (không phải PK), FK composite, FK bị disable
CREATE TABLE sales.Customer(
  CustomerId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Customer PRIMARY KEY,
  TaxCode varchar(20) NOT NULL CONSTRAINT UQ_Cust_Tax UNIQUE,
  Name nvarchar(200) NOT NULL,
  SalesRepId int NULL CONSTRAINT FK_Cust_Rep REFERENCES hr.Employee(EmpId) ON DELETE SET NULL
);
CREATE TABLE sales.[Order](
  OrderId bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Order PRIMARY KEY,
  OrderNo varchar(20) NOT NULL CONSTRAINT UQ_Order_No UNIQUE,
  CustomerId int NOT NULL CONSTRAINT FK_Order_Customer REFERENCES sales.Customer(CustomerId),
  OrderDate date NOT NULL,
  Status tinyint NOT NULL CONSTRAINT DF_Order_Status DEFAULT (0) CONSTRAINT CK_Order_Status CHECK (Status BETWEEN 0 AND 4),
  Total decimal(18,2) NOT NULL CONSTRAINT DF_Order_Total DEFAULT (0)
);
CREATE INDEX IX_Order_Cust_Date ON sales.[Order](CustomerId, OrderDate DESC) INCLUDE (Total, Status);
CREATE INDEX IX_Order_Open ON sales.[Order](OrderDate) INCLUDE (CustomerId) WHERE Status < 3;
CREATE TABLE sales.OrderLine(
  OrderId bigint NOT NULL,
  [LineNo] int NOT NULL,
  ProductId int NOT NULL,
  Qty int NOT NULL CONSTRAINT CK_Line_Qty CHECK (Qty > 0),
  UnitPrice decimal(18,2) NOT NULL,
  CONSTRAINT PK_OrderLine PRIMARY KEY (OrderId, [LineNo]),
  CONSTRAINT FK_Line_Order FOREIGN KEY (OrderId) REFERENCES sales.[Order](OrderId) ON DELETE CASCADE,
  CONSTRAINT FK_Line_Product FOREIGN KEY (ProductId) REFERENCES inv.Product(ProductId)
);
CREATE INDEX IX_Line_Product ON sales.OrderLine(ProductId) INCLUDE (Qty, UnitPrice);
CREATE TABLE sales.Shipment(
  ShipmentId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Shipment PRIMARY KEY,
  OrderNo varchar(20) NOT NULL,
  WhCode char(4) NOT NULL,
  ProductId int NOT NULL,
  ShippedQty int NOT NULL,
  ShippedAt datetime2(0) NULL,
  CONSTRAINT FK_Ship_OrderNo FOREIGN KEY (OrderNo) REFERENCES sales.[Order](OrderNo),
  CONSTRAINT FK_Ship_Stock FOREIGN KEY (WhCode, ProductId) REFERENCES inv.Stock(WhCode, ProductId)
);
ALTER TABLE sales.Shipment NOCHECK CONSTRAINT FK_Ship_Stock;
CREATE INDEX IX_Ship_Order ON sales.Shipment(OrderNo);
GO
-- ---------- Function / View / Proc / Trigger
CREATE FUNCTION sales.fn_OrderTotal(@OrderId bigint) RETURNS decimal(18,2)
AS
BEGIN
  RETURN (SELECT ISNULL(SUM(Qty * UnitPrice), 0) FROM sales.OrderLine WHERE OrderId = @OrderId);
END
GO
CREATE FUNCTION hr.fn_Subordinates(@EmpId int) RETURNS TABLE
AS RETURN
(
  WITH t AS (
    SELECT EmpId, ManagerId, 0 AS Lvl FROM hr.Employee WHERE EmpId = @EmpId
    UNION ALL
    SELECT e.EmpId, e.ManagerId, t.Lvl + 1 FROM hr.Employee e JOIN t ON e.ManagerId = t.EmpId
  )
  SELECT EmpId, ManagerId, Lvl FROM t
)
GO
CREATE VIEW sales.vOrderSummary WITH SCHEMABINDING
AS
SELECT o.OrderId, o.OrderNo, o.CustomerId, COUNT_BIG(*) AS Lines, SUM(l.Qty * l.UnitPrice) AS Amount
FROM sales.[Order] o JOIN sales.OrderLine l ON l.OrderId = o.OrderId
GROUP BY o.OrderId, o.OrderNo, o.CustomerId
GO
CREATE UNIQUE CLUSTERED INDEX CX_vOrderSummary ON sales.vOrderSummary(OrderId);
GO
CREATE VIEW sales.vCustomerRevenue
AS
SELECT c.CustomerId, c.Name, ISNULL(SUM(v.Amount), 0) AS Revenue, COUNT(v.OrderId) AS Orders
FROM sales.Customer c LEFT JOIN sales.vOrderSummary v ON v.CustomerId = c.CustomerId
GROUP BY c.CustomerId, c.Name
GO
CREATE PROCEDURE sales.usp_RecalcOrderTotal @OrderId bigint
AS
BEGIN
  SET NOCOUNT ON;
  UPDATE sales.[Order] SET Total = sales.fn_OrderTotal(@OrderId) WHERE OrderId = @OrderId;
END
GO
CREATE PROCEDURE sales.usp_CreateOrder @CustomerId int, @OrderNo varchar(20), @OrderId bigint OUTPUT
AS
BEGIN
  SET NOCOUNT ON;
  INSERT sales.[Order](OrderNo, CustomerId, OrderDate) VALUES (@OrderNo, @CustomerId, CAST(GETDATE() AS date));
  SET @OrderId = SCOPE_IDENTITY();
END
GO
-- proc gọi proc khác (dependency)
CREATE PROCEDURE sales.usp_AddLine @OrderId bigint, @ProductId int, @Qty int
AS
BEGIN
  SET NOCOUNT ON;
  DECLARE @LineNo int = (SELECT ISNULL(MAX([LineNo]), 0) + 1 FROM sales.OrderLine WHERE OrderId = @OrderId);
  INSERT sales.OrderLine(OrderId, [LineNo], ProductId, Qty, UnitPrice)
  SELECT @OrderId, @LineNo, ProductId, @Qty, Price FROM inv.Product WHERE ProductId = @ProductId;
  EXEC sales.usp_RecalcOrderTotal @OrderId;
END
GO
CREATE PROCEDURE sales.usp_TopCustomers @Top int = 10
AS
SELECT TOP (@Top) CustomerId, Name, Revenue, Orders FROM sales.vCustomerRevenue ORDER BY Revenue DESC, CustomerId;
GO
CREATE PROCEDURE hr.usp_OrgChart @EmpId int
AS
SELECT e.EmpId, e.FullName, s.Lvl
FROM hr.fn_Subordinates(@EmpId) s JOIN hr.Employee e ON e.EmpId = s.EmpId
ORDER BY s.Lvl, e.EmpId
OPTION (MAXRECURSION 100);
GO
CREATE PROCEDURE inv.usp_StockReport @WhCode char(4) = NULL
AS
SELECT s.WhCode, c.Name AS Category, COUNT(*) AS Products, SUM(s.Qty) AS Qty, SUM(s.Qty * p.Cost) AS Value
FROM inv.Stock s JOIN inv.Product p ON p.ProductId = s.ProductId JOIN inv.Category c ON c.CategoryId = p.CategoryId
WHERE @WhCode IS NULL OR s.WhCode = @WhCode
GROUP BY s.WhCode, c.Name
ORDER BY s.WhCode, c.Name;
GO
CREATE TRIGGER sales.trg_OrderLine_Total ON sales.OrderLine AFTER INSERT, UPDATE, DELETE
AS
BEGIN
  SET NOCOUNT ON;
  UPDATE o SET Total = sales.fn_OrderTotal(o.OrderId)
  FROM sales.[Order] o
  WHERE o.OrderId IN (SELECT OrderId FROM inserted UNION SELECT OrderId FROM deleted);
END
GO
"""

# ============================================================== TARGET (phiên bản cũ)
TGT_SCHEMA = """
CREATE TABLE hr.Department(
  DeptId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Department PRIMARY KEY,
  Code varchar(10) NOT NULL CONSTRAINT UQ_Dept_Code UNIQUE,
  Name nvarchar(100) NOT NULL,
  ParentDeptId int NULL CONSTRAINT FK_Dept_Parent REFERENCES hr.Department(DeptId)
);
CREATE TABLE hr.Employee(
  EmpId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Employee PRIMARY KEY,
  EmpCode varchar(20) NOT NULL,
  FullName nvarchar(150) NOT NULL,
  Email varchar(100) NULL,
  DeptId int NOT NULL CONSTRAINT FK_Emp_Dept REFERENCES hr.Department(DeptId),
  ManagerId int NULL,
  HireDate date NOT NULL,
  Salary decimal(12,2) NOT NULL,
  IsActive bit NOT NULL CONSTRAINT DF_Emp_IsActive DEFAULT (1),
  Phone varchar(20) NULL
);
CREATE UNIQUE INDEX UX_Emp_Code ON hr.Employee(EmpCode);
CREATE INDEX IX_Emp_Dept ON hr.Employee(DeptId);

CREATE TABLE inv.Category(
  CategoryId int NOT NULL CONSTRAINT PK_Category PRIMARY KEY,
  Name nvarchar(100) NOT NULL,
  ParentId int NULL CONSTRAINT FK_Category_Parent REFERENCES inv.Category(CategoryId)
);
CREATE TABLE inv.Product(
  ProductId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Product PRIMARY KEY CLUSTERED,
  Sku varchar(20) NOT NULL,
  Name nvarchar(200) NOT NULL,
  CategoryId int NOT NULL CONSTRAINT FK_Product_Category REFERENCES inv.Category(CategoryId),
  Price decimal(18,2) NOT NULL,
  Cost decimal(18,2) NOT NULL,
  CreatedAt datetime2(3) NOT NULL CONSTRAINT DF_Product_CreatedAt DEFAULT (sysutcdatetime())
);
CREATE UNIQUE INDEX UX_Product_Sku ON inv.Product(Sku);
CREATE INDEX IX_Product_Category ON inv.Product(CategoryId);
CREATE TABLE inv.Warehouse(WhCode char(4) NOT NULL CONSTRAINT PK_Warehouse PRIMARY KEY, Name nvarchar(100) NOT NULL);
CREATE TABLE inv.Stock(
  WhCode char(4) NOT NULL,
  ProductId int NOT NULL,
  Qty int NOT NULL,
  CONSTRAINT PK_Stock PRIMARY KEY (WhCode, ProductId),
  CONSTRAINT FK_Stock_Wh FOREIGN KEY (WhCode) REFERENCES inv.Warehouse(WhCode),
  CONSTRAINT FK_Stock_Product FOREIGN KEY (ProductId) REFERENCES inv.Product(ProductId)
);

CREATE TABLE sales.Customer(
  CustomerId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Customer PRIMARY KEY,
  TaxCode varchar(20) NOT NULL CONSTRAINT UQ_Cust_Tax UNIQUE,
  Name nvarchar(200) NOT NULL,
  SalesRepId int NULL CONSTRAINT FK_Cust_Rep REFERENCES hr.Employee(EmpId)
);
CREATE TABLE sales.[Order](
  OrderId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Order PRIMARY KEY,
  OrderNo varchar(20) NOT NULL,
  CustomerId int NOT NULL CONSTRAINT FK_Order_Customer REFERENCES sales.Customer(CustomerId),
  OrderDate date NOT NULL,
  Status tinyint NOT NULL CONSTRAINT DF_Order_Status DEFAULT (0),
  Total decimal(18,2) NOT NULL CONSTRAINT DF_Order_Total DEFAULT (0)
);
CREATE INDEX IX_Order_Cust_Date ON sales.[Order](CustomerId, OrderDate);
CREATE TABLE sales.OrderLine(
  OrderId int NOT NULL,
  [LineNo] int NOT NULL,
  ProductId int NOT NULL,
  Qty int NOT NULL,
  UnitPrice decimal(10,2) NOT NULL,
  CONSTRAINT PK_OrderLine PRIMARY KEY (OrderId, [LineNo]),
  CONSTRAINT FK_Line_Order FOREIGN KEY (OrderId) REFERENCES sales.[Order](OrderId),
  CONSTRAINT FK_Line_Product FOREIGN KEY (ProductId) REFERENCES inv.Product(ProductId)
);
-- bảng chỉ có ở Target, có FK tới bảng sẽ bị ALTER
CREATE TABLE sales.OrderNote(
  NoteId int IDENTITY PRIMARY KEY,
  OrderId int NOT NULL CONSTRAINT FK_Note_Order REFERENCES sales.[Order](OrderId),
  Note nvarchar(500) NULL
);
GO
CREATE FUNCTION sales.fn_OrderTotal(@OrderId int) RETURNS decimal(18,2)
AS
BEGIN
  RETURN (SELECT ISNULL(SUM(Qty * UnitPrice), 0) FROM sales.OrderLine WHERE OrderId = @OrderId);
END
GO
-- view cũ (không SCHEMABINDING, không index)
CREATE VIEW sales.vOrderSummary
AS
SELECT o.OrderId, o.OrderNo, o.CustomerId, COUNT_BIG(*) AS Lines, SUM(l.Qty * l.UnitPrice) AS Amount
FROM sales.[Order] o JOIN sales.OrderLine l ON l.OrderId = o.OrderId
GROUP BY o.OrderId, o.OrderNo, o.CustomerId
GO
CREATE PROCEDURE sales.usp_RecalcOrderTotal @OrderId int
AS
BEGIN
  SET NOCOUNT ON;
  UPDATE sales.[Order] SET Total = sales.fn_OrderTotal(@OrderId) WHERE OrderId = @OrderId;
END
GO
CREATE PROCEDURE sales.usp_CreateOrder @CustomerId int, @OrderNo varchar(20), @OrderId bigint OUTPUT
AS
BEGIN
  SET NOCOUNT ON;
  INSERT sales.[Order](OrderNo, CustomerId, OrderDate) VALUES (@OrderNo, @CustomerId, CAST(GETDATE() AS date));
  SET @OrderId = SCOPE_IDENTITY();
END
GO
-- phiên bản cũ: không tính lại tổng
CREATE PROCEDURE sales.usp_AddLine @OrderId int, @ProductId int, @Qty int
AS
BEGIN
  SET NOCOUNT ON;
  DECLARE @LineNo int = (SELECT ISNULL(MAX([LineNo]), 0) + 1 FROM sales.OrderLine WHERE OrderId = @OrderId);
  INSERT sales.OrderLine(OrderId, [LineNo], ProductId, Qty, UnitPrice)
  SELECT @OrderId, @LineNo, ProductId, @Qty, Price FROM inv.Product WHERE ProductId = @ProductId;
END
GO
-- proc chỉ có ở Target, phụ thuộc bảng chỉ có ở Target
CREATE PROCEDURE sales.usp_AddNote @OrderId int, @Note nvarchar(500)
AS
INSERT sales.OrderNote(OrderId, Note) VALUES (@OrderId, @Note);
GO
CREATE PROCEDURE inv.usp_StockReport @WhCode char(4) = NULL
AS
SELECT s.WhCode, COUNT(*) AS Products, SUM(s.Qty) AS Qty
FROM inv.Stock s
WHERE @WhCode IS NULL OR s.WhCode = @WhCode
GROUP BY s.WhCode;
GO
"""

# ============================================================== DATA (dùng chung, có tham số)
def data(src: bool):
    ord_hi = 20000 if src else 19000
    prod_hi = 500 if src else 480
    emp_hi = 220 if src else 200
    s = []
    s.append("""
SET NOCOUNT ON;
-- Department (cây)
SET IDENTITY_INSERT hr.Department ON;
INSERT hr.Department(DeptId, Code, Name, ParentDeptId) VALUES
 (1,'HQ',N'Tổng công ty',NULL),(2,'FIN',N'Tài chính',1),(3,'OPS',N'Vận hành',1),(4,'IT',N'Công nghệ',1),
 (5,'ACC',N'Kế toán',2),(6,'TRE',N'Ngân quỹ',2),(7,'LOG',N'Kho vận',3),(8,'PRO',N'Sản xuất',3),(9,'DEV',N'Phát triển',4),(10,'INF',N'Hạ tầng',4);
SET IDENTITY_INSERT hr.Department OFF;
""")
    if src:
        s.append("""
SET IDENTITY_INSERT hr.Department ON;
INSERT hr.Department(DeptId, Code, Name, ParentDeptId) VALUES (11,'DATA',N'Dữ liệu & AI',4);
SET IDENTITY_INSERT hr.Department OFF;
""")
    # Employees: quản lý theo cây (self FK)
    s.append(f"""
SET IDENTITY_INSERT hr.Employee ON;
;WITH n AS (SELECT TOP ({200}) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects)
INSERT hr.Employee(EmpId, EmpCode, FullName, Email, DeptId, ManagerId, HireDate, Salary, IsActive)
SELECT i, CONCAT('E', FORMAT(i,'0000')), CONCAT(N'Nhân viên ', i), CONCAT('e', i, '@corp.vn'),
       ((i - 1) % 10) + 1, CASE WHEN i = 1 THEN NULL ELSE (i - 2) / 5 + 1 END,
       DATEADD(day, i * 7, '2015-01-01'), 10000000 + i * 12345.67, CASE WHEN i % 17 = 0 THEN 0 ELSE 1 END
FROM n;
SET IDENTITY_INSERT hr.Employee OFF;
""")
    if src:
        # Nhân viên mới: tham chiếu quản lý "về phía trước" (id lớn hơn), thuộc phòng mới 11
        s.append("""
SET IDENTITY_INSERT hr.Employee ON;
ALTER TABLE hr.Employee NOCHECK CONSTRAINT FK_Emp_Manager;
;WITH n AS (SELECT TOP (20) 200 + ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects)
INSERT hr.Employee(EmpId, EmpCode, FullName, Email, DeptId, ManagerId, HireDate, Salary, IsActive)
SELECT i, CONCAT('E', FORMAT(i,'0000')), CONCAT(N'Nhân viên mới ', i), CONCAT('new', i, '@corp.vn'),
       11, CASE WHEN i = 220 THEN 4 ELSE 220 END, '2026-06-01', 25000000, 1
FROM n;
ALTER TABLE hr.Employee WITH CHECK CHECK CONSTRAINT FK_Emp_Manager;
SET IDENTITY_INSERT hr.Employee OFF;
-- FK vòng: phòng ban trỏ tới trưởng phòng
UPDATE hr.Department SET ManagerEmpId = DeptId * 3 WHERE DeptId <= 10;
UPDATE hr.Department SET ManagerEmpId = 220 WHERE DeptId = 11;
-- đổi quản lý 20 người (update tự tham chiếu)
UPDATE hr.Employee SET ManagerId = 1 WHERE EmpId BETWEEN 100 AND 119;
UPDATE hr.Employee SET Salary = Salary * 1.1 WHERE DeptId = 9;
""")
    else:
        s.append("""
UPDATE hr.Employee SET Phone = CONCAT('09', FORMAT(EmpId, '00000000')) WHERE EmpId % 3 = 0;
UPDATE hr.Employee SET Email = NULL WHERE EmpId % 50 = 0;
""")
    # Category / Product / Warehouse / Stock
    s.append(f"""
INSERT inv.Category(CategoryId, Name, ParentId) VALUES (1,N'Tất cả',NULL);
;WITH n AS (SELECT TOP (19) 1 + ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects)
INSERT inv.Category(CategoryId, Name, ParentId) SELECT i, CONCAT(N'Nhóm ', i), CASE WHEN i <= 5 THEN 1 ELSE (i % 4) + 2 END FROM n;
SET IDENTITY_INSERT inv.Product ON;
;WITH n AS (SELECT TOP ({prod_hi}) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects)
INSERT inv.Product(ProductId, Sku, Name, CategoryId, Price, Cost, CreatedAt)
SELECT i, CONCAT('SKU-', FORMAT(i,'00000')), CONCAT(N'Sản phẩm ', i), (i % 19) + 2, 10000 + (i % 97) * 1000, 7000 + (i % 89) * 700, DATEADD(minute, i, '2024-01-01')
FROM n;
SET IDENTITY_INSERT inv.Product OFF;
INSERT inv.Warehouse VALUES ('HN01',N'Kho Hà Nội'),('HCM1',N'Kho Hồ Chí Minh'),('DN01',N'Kho Đà Nẵng');
INSERT inv.Stock(WhCode, ProductId, Qty) SELECT w.WhCode, p.ProductId, (p.ProductId * 7 + LEN(w.WhCode) * 13) % 500 FROM inv.Warehouse w CROSS JOIN inv.Product p;
""")
    if src:
        s.append("UPDATE inv.Product SET Price = Price + 500 WHERE ProductId % 25 = 0;\nUPDATE inv.Stock SET Qty = Qty + 1 WHERE WhCode = 'HCM1' AND ProductId % 10 = 0;\n")
    # Customers
    s.append("""
SET IDENTITY_INSERT sales.Customer ON;
;WITH n AS (SELECT TOP (1000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b)
INSERT sales.Customer(CustomerId, TaxCode, Name, SalesRepId) SELECT i, CONCAT('03', FORMAT(i, '00000000')), CONCAT(N'Công ty TNHH ', i), (i % 200) + 1 FROM n;
SET IDENTITY_INSERT sales.Customer OFF;
""")
    if not src:
        s.append("""
SET IDENTITY_INSERT sales.Customer ON;
INSERT sales.Customer(CustomerId, TaxCode, Name, SalesRepId) VALUES (1001, '0399999999', N'Khách hàng cũ (sẽ bị xóa)', 5);
SET IDENTITY_INSERT sales.Customer OFF;
""")
    # Orders + Lines (trigger tính Total ở source; target không có trigger -> tính tay)
    s.append(f"""
SET IDENTITY_INSERT sales.[Order] ON;
;WITH n AS (SELECT TOP ({ord_hi}) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b)
INSERT sales.[Order](OrderId, OrderNo, CustomerId, OrderDate, Status, Total)
SELECT i, CONCAT('SO', FORMAT(i, '000000')), (i % 1000) + 1, DATEADD(day, i % 900, '2024-01-01'), i % 5, 0 FROM n;
SET IDENTITY_INSERT sales.[Order] OFF;
;WITH n AS (SELECT TOP ({ord_hi}) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b),
      k AS (SELECT 1 ln UNION ALL SELECT 2 UNION ALL SELECT 3)
INSERT sales.OrderLine(OrderId, [LineNo], ProductId, Qty, UnitPrice)
SELECT n.i, k.ln, ((n.i * 3 + k.ln * 11) % {prod_hi}) + 1, (n.i + k.ln) % 9 + 1, 10000 + ((n.i * 3 + k.ln * 11) % 97) * 1000
FROM n CROSS JOIN k;
""")
    if not src:
        s.append("""
UPDATE o SET Total = x.T FROM sales.[Order] o JOIN (SELECT OrderId, SUM(Qty * UnitPrice) T FROM sales.OrderLine GROUP BY OrderId) x ON x.OrderId = o.OrderId;
-- đơn hàng chỉ có ở Target (của khách 1001) + note
SET IDENTITY_INSERT sales.[Order] ON;
INSERT sales.[Order](OrderId, OrderNo, CustomerId, OrderDate, Status, Total)
SELECT 30000 + i, CONCAT('OLD', i), 1001, '2023-01-01', 4, 0 FROM (VALUES (1),(2),(3),(4),(5)) v(i);
SET IDENTITY_INSERT sales.[Order] OFF;
INSERT sales.OrderLine(OrderId, [LineNo], ProductId, Qty, UnitPrice) SELECT 30000 + i, 1, i, 1, 1000 FROM (VALUES (1),(2),(3),(4),(5)) v(i);
INSERT sales.OrderNote(OrderId, Note) SELECT TOP (300) OrderId, N'ghi chú' FROM sales.[Order] ORDER BY OrderId;
-- dữ liệu lệch
UPDATE sales.[Order] SET Status = (Status + 1) % 5 WHERE OrderId % 40 = 0;
UPDATE sales.OrderLine SET Qty = Qty + 1 WHERE OrderId % 20 = 0 AND [LineNo] = 2;
DELETE sales.OrderLine WHERE OrderId % 333 = 0 AND [LineNo] = 3;
UPDATE inv.Stock SET Qty = 0 WHERE WhCode = 'DN01' AND ProductId % 7 = 0;
""")
    else:
        s.append("""
UPDATE sales.[Order] SET Status = 4 WHERE OrderId % 1000 = 0;
-- Shipment: FK tới UNIQUE OrderNo + FK composite tới Stock (FK này bị disable)
INSERT sales.Shipment(OrderNo, WhCode, ProductId, ShippedQty, ShippedAt)
SELECT TOP (2000) o.OrderNo, CASE o.OrderId % 3 WHEN 0 THEN 'HN01' WHEN 1 THEN 'HCM1' ELSE 'DN01' END, l.ProductId, l.Qty, DATEADD(day, 2, CAST(o.OrderDate AS datetime2(0)))
FROM sales.[Order] o JOIN sales.OrderLine l ON l.OrderId = o.OrderId AND l.[LineNo] = 1
ORDER BY o.OrderId;
INSERT sales.Shipment(OrderNo, WhCode, ProductId, ShippedQty) VALUES ('SO000001', 'XX99', 99999, 1); -- vi phạm FK đang disable
""")
    s.append("GO\n")
    return "".join(s)

with open(os.path.join(HERE, "erp_src.sql"), "w", encoding="utf-8") as f:
    f.write(header("ErpSrc") + SRC_SCHEMA + data(True))
with open(os.path.join(HERE, "erp_tgt.sql"), "w", encoding="utf-8") as f:
    f.write(header("ErpTgt") + TGT_SCHEMA + data(False))
print("ok")
