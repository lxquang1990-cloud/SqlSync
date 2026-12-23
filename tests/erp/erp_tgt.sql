
IF DB_ID('ErpTgt') IS NOT NULL BEGIN ALTER DATABASE [ErpTgt] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [ErpTgt]; END
GO
CREATE DATABASE [ErpTgt];
GO
USE [ErpTgt];
GO
SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON; SET CONCAT_NULL_YIELDS_NULL ON; SET NUMERIC_ROUNDABORT OFF;
GO
CREATE SCHEMA hr;
GO
CREATE SCHEMA inv;
GO
CREATE SCHEMA sales;
GO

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

SET NOCOUNT ON;
-- Department (cây)
SET IDENTITY_INSERT hr.Department ON;
INSERT hr.Department(DeptId, Code, Name, ParentDeptId) VALUES
 (1,'HQ',N'Tổng công ty',NULL),(2,'FIN',N'Tài chính',1),(3,'OPS',N'Vận hành',1),(4,'IT',N'Công nghệ',1),
 (5,'ACC',N'Kế toán',2),(6,'TRE',N'Ngân quỹ',2),(7,'LOG',N'Kho vận',3),(8,'PRO',N'Sản xuất',3),(9,'DEV',N'Phát triển',4),(10,'INF',N'Hạ tầng',4);
SET IDENTITY_INSERT hr.Department OFF;

SET IDENTITY_INSERT hr.Employee ON;
;WITH n AS (SELECT TOP (200) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects)
INSERT hr.Employee(EmpId, EmpCode, FullName, Email, DeptId, ManagerId, HireDate, Salary, IsActive)
SELECT i, CONCAT('E', FORMAT(i,'0000')), CONCAT(N'Nhân viên ', i), CONCAT('e', i, '@corp.vn'),
       ((i - 1) % 10) + 1, CASE WHEN i = 1 THEN NULL ELSE (i - 2) / 5 + 1 END,
       DATEADD(day, i * 7, '2015-01-01'), 10000000 + i * 12345.67, CASE WHEN i % 17 = 0 THEN 0 ELSE 1 END
FROM n;
SET IDENTITY_INSERT hr.Employee OFF;

UPDATE hr.Employee SET Phone = CONCAT('09', FORMAT(EmpId, '00000000')) WHERE EmpId % 3 = 0;
UPDATE hr.Employee SET Email = NULL WHERE EmpId % 50 = 0;

INSERT inv.Category(CategoryId, Name, ParentId) VALUES (1,N'Tất cả',NULL);
;WITH n AS (SELECT TOP (19) 1 + ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects)
INSERT inv.Category(CategoryId, Name, ParentId) SELECT i, CONCAT(N'Nhóm ', i), CASE WHEN i <= 5 THEN 1 ELSE (i % 4) + 2 END FROM n;
SET IDENTITY_INSERT inv.Product ON;
;WITH n AS (SELECT TOP (480) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects)
INSERT inv.Product(ProductId, Sku, Name, CategoryId, Price, Cost, CreatedAt)
SELECT i, CONCAT('SKU-', FORMAT(i,'00000')), CONCAT(N'Sản phẩm ', i), (i % 19) + 2, 10000 + (i % 97) * 1000, 7000 + (i % 89) * 700, DATEADD(minute, i, '2024-01-01')
FROM n;
SET IDENTITY_INSERT inv.Product OFF;
INSERT inv.Warehouse VALUES ('HN01',N'Kho Hà Nội'),('HCM1',N'Kho Hồ Chí Minh'),('DN01',N'Kho Đà Nẵng');
INSERT inv.Stock(WhCode, ProductId, Qty) SELECT w.WhCode, p.ProductId, (p.ProductId * 7 + LEN(w.WhCode) * 13) % 500 FROM inv.Warehouse w CROSS JOIN inv.Product p;

SET IDENTITY_INSERT sales.Customer ON;
;WITH n AS (SELECT TOP (1000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b)
INSERT sales.Customer(CustomerId, TaxCode, Name, SalesRepId) SELECT i, CONCAT('03', FORMAT(i, '00000000')), CONCAT(N'Công ty TNHH ', i), (i % 200) + 1 FROM n;
SET IDENTITY_INSERT sales.Customer OFF;

SET IDENTITY_INSERT sales.Customer ON;
INSERT sales.Customer(CustomerId, TaxCode, Name, SalesRepId) VALUES (1001, '0399999999', N'Khách hàng cũ (sẽ bị xóa)', 5);
SET IDENTITY_INSERT sales.Customer OFF;

SET IDENTITY_INSERT sales.[Order] ON;
;WITH n AS (SELECT TOP (19000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b)
INSERT sales.[Order](OrderId, OrderNo, CustomerId, OrderDate, Status, Total)
SELECT i, CONCAT('SO', FORMAT(i, '000000')), (i % 1000) + 1, DATEADD(day, i % 900, '2024-01-01'), i % 5, 0 FROM n;
SET IDENTITY_INSERT sales.[Order] OFF;
;WITH n AS (SELECT TOP (19000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b),
      k AS (SELECT 1 ln UNION ALL SELECT 2 UNION ALL SELECT 3)
INSERT sales.OrderLine(OrderId, [LineNo], ProductId, Qty, UnitPrice)
SELECT n.i, k.ln, ((n.i * 3 + k.ln * 11) % 480) + 1, (n.i + k.ln) % 9 + 1, 10000 + ((n.i * 3 + k.ln * 11) % 97) * 1000
FROM n CROSS JOIN k;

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
GO
