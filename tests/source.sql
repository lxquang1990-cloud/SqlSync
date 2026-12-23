IF DB_ID('SalesSrc') IS NOT NULL BEGIN ALTER DATABASE SalesSrc SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE SalesSrc; END
GO
CREATE DATABASE SalesSrc;
GO
USE SalesSrc;
GO
CREATE SCHEMA sales;
GO
CREATE SEQUENCE dbo.seqInvoice AS int START WITH 1000 INCREMENT BY 1;
CREATE TABLE dbo.Customers(
  Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Customers PRIMARY KEY,
  Code varchar(20) NOT NULL CONSTRAINT UQ_Customers_Code UNIQUE,
  Name nvarchar(200) NOT NULL,
  Email nvarchar(200) NULL,
  CreatedAt datetime2(3) NOT NULL CONSTRAINT DF_Customers_CreatedAt DEFAULT (sysutcdatetime()),
  IsActive bit NOT NULL DEFAULT (1),
  Balance decimal(18,2) NULL,
  FullInfo AS (Code + ' - ' + Name),
  InvoiceNo int NULL DEFAULT (NEXT VALUE FOR dbo.seqInvoice)
);
CREATE TABLE sales.Orders(
  OrderId bigint IDENTITY(1,1) PRIMARY KEY,
  CustomerId int NOT NULL CONSTRAINT FK_Orders_Customers REFERENCES dbo.Customers(Id),
  OrderDate date NOT NULL,
  Total money NOT NULL CONSTRAINT CK_Orders_Total CHECK (Total >= 0),
  Note nvarchar(max) NULL,
  Ts datetime NULL,
  RowVer rowversion
);
CREATE INDEX IX_Orders_Customer ON sales.Orders(CustomerId) INCLUDE (Total);
CREATE TABLE dbo.Products(
  Sku nvarchar(50) NOT NULL PRIMARY KEY,
  Name nvarchar(200) NOT NULL,
  Price decimal(10,2) NOT NULL,
  Tags xml NULL,
  RowGuid uniqueidentifier NOT NULL DEFAULT (newid()),
  Pic varbinary(max) NULL,
  Loc geography NULL
);
CREATE TABLE dbo.OrderItems(
  OrderId bigint NOT NULL REFERENCES sales.Orders(OrderId) ON DELETE CASCADE,
  Sku nvarchar(50) NOT NULL REFERENCES dbo.Products(Sku),
  Qty int NOT NULL,
  CONSTRAINT PK_OrderItems PRIMARY KEY (OrderId, Sku)
);
CREATE TABLE dbo.GuidKeyed(Id uniqueidentifier NOT NULL PRIMARY KEY, V int NULL, T time(3) NULL, O datetimeoffset NULL, F float NULL);
CREATE TABLE dbo.Counters(Id int IDENTITY(10,5) NOT NULL PRIMARY KEY, Name nvarchar(50) NOT NULL);
CREATE TABLE dbo.Logs(Message nvarchar(400) NULL, At datetime NULL);
CREATE TABLE dbo.OnlySrc(Id int NOT NULL PRIMARY KEY, X nvarchar(10) NULL);
GO
CREATE FUNCTION dbo.fn_OrderTotal(@CustomerId int) RETURNS money AS
BEGIN
  RETURN (SELECT SUM(Total) FROM sales.Orders WHERE CustomerId = @CustomerId);
END
GO
CREATE VIEW dbo.vCustomerOrders AS
SELECT c.Id, c.Name, dbo.fn_OrderTotal(c.Id) AS Total, COUNT(o.OrderId) AS Cnt
FROM dbo.Customers c LEFT JOIN sales.Orders o ON o.CustomerId = c.Id
GROUP BY c.Id, c.Name
GO
CREATE PROCEDURE dbo.usp_GetCustomer @Id int AS
BEGIN
  SET NOCOUNT ON;
  SELECT * FROM dbo.vCustomerOrders WHERE Id = @Id;
END
GO
CREATE TRIGGER dbo.trg_Customers_Upd ON dbo.Customers AFTER UPDATE AS
BEGIN
  SET NOCOUNT ON;
  INSERT dbo.Logs(Message, At) SELECT N'upd ' + CAST(Id AS nvarchar(20)), GETDATE() FROM inserted;
END
GO
CREATE SYNONYM dbo.Cust FOR dbo.Customers;
GO
-- DATA
SET IDENTITY_INSERT dbo.Customers ON;
INSERT dbo.Customers(Id, Code, Name, Email, CreatedAt, IsActive, Balance) VALUES
(1,'C001',N'Nguyễn Văn A','a@x.vn','2024-01-01 10:00:00.123',1,100.50),
(2,'C002',N'Trần Thị B',NULL,'2024-02-01',1,0),
(3,'C003',N'Lê C','c@x.vn','2024-03-01',0,NULL),
(5,'C005',N'Phạm D (mới)','d@x.vn','2024-05-01',1,55),
(6,'C006',N'Dòng có '' nháy',NULL,'2024-06-01',1,1);
SET IDENTITY_INSERT dbo.Customers OFF;
SET IDENTITY_INSERT sales.Orders ON;
INSERT sales.Orders(OrderId, CustomerId, OrderDate, Total, Note, Ts) VALUES
(1,1,'2024-01-05',150,N'Đơn 1','2024-01-05 08:00:00.997'),(2,1,'2024-01-06',20,NULL,NULL),(3,2,'2024-02-02',99.99,N'line1
GO
line3',NULL),(4,5,'2024-05-02',10,NULL,NULL);
SET IDENTITY_INSERT sales.Orders OFF;
INSERT dbo.Products(Sku, Name, Price, Tags, RowGuid, Pic, Loc) VALUES
(N'SKU-1',N'Bút',5,N'<t>a</t>','11111111-1111-1111-1111-111111111111',0x0102,geography::Point(10.8,106.6,4326)),
(N'SKU-2',N'Vở',12.5,NULL,'22222222-2222-2222-2222-222222222222',NULL,NULL),
(N'sku-3',N'Thước',3,NULL,'33333333-3333-3333-3333-333333333333',NULL,NULL),
(N'Ä-đặc biệt',N'Đặc biệt',1,NULL,'44444444-4444-4444-4444-444444444444',NULL,NULL);
INSERT dbo.OrderItems VALUES (1,N'SKU-1',2),(1,N'SKU-2',1),(2,N'sku-3',5),(3,N'SKU-1',1),(4,N'Ä-đặc biệt',1);
INSERT dbo.GuidKeyed VALUES ('6F9619FF-8B86-D011-B42D-00C04FC964FF',1,'10:00:00.123','2024-01-01 10:00:00 +07:00',1.5),
 ('00000000-0000-0000-0000-000000000001',2,NULL,NULL,0.1),('FFFFFFFF-0000-0000-0000-000000000000',3,NULL,NULL,NULL),
 ('00000000-0000-0000-0000-010000000000',4,NULL,NULL,NULL);
INSERT dbo.Counters(Name) VALUES (N'a'),(N'b'),(N'c');
INSERT dbo.Logs VALUES (N'x', '2024-01-01'),(N'y',NULL);
INSERT dbo.OnlySrc VALUES (1,N'a');
GO
