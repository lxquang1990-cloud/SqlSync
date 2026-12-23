IF DB_ID('SalesTgt') IS NOT NULL BEGIN ALTER DATABASE SalesTgt SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE SalesTgt; END
GO
CREATE DATABASE SalesTgt;
GO
USE SalesTgt;
GO
CREATE SCHEMA legacy;
GO
CREATE TABLE dbo.Customers(
  Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Customers PRIMARY KEY,
  Code varchar(20) NOT NULL,
  Name nvarchar(100) NULL,
  CreatedAt datetime2(3) NOT NULL CONSTRAINT DF_Customers_CreatedAt DEFAULT (getdate()),
  IsActive bit NOT NULL DEFAULT (0),
  Balance decimal(10,2) NULL,
  Fax varchar(20) NULL
);
CREATE INDEX IX_Customers_Name ON dbo.Customers(Name);
CREATE TABLE sales_tmp(Id int);
GO
CREATE SCHEMA sales;
GO
CREATE TABLE sales.Orders(
  OrderId bigint IDENTITY(1,1) PRIMARY KEY,
  CustomerId int NOT NULL CONSTRAINT FK_Orders_Customers REFERENCES dbo.Customers(Id),
  OrderDate date NOT NULL,
  Total money NOT NULL,
  Note nvarchar(max) NULL,
  Ts datetime NULL,
  RowVer rowversion
);
CREATE INDEX IX_Orders_Date ON sales.Orders(OrderDate);
CREATE TABLE dbo.Products(
  Sku nvarchar(50) NOT NULL PRIMARY KEY,
  Name nvarchar(200) NOT NULL,
  Price decimal(10,2) NULL,
  Tags xml NULL,
  RowGuid uniqueidentifier NOT NULL DEFAULT (newid()),
  Pic varbinary(max) NULL,
  Loc geography NULL
);
CREATE TABLE dbo.OrderItems(
  OrderId bigint NOT NULL REFERENCES sales.Orders(OrderId),
  Sku nvarchar(50) NOT NULL REFERENCES dbo.Products(Sku),
  Qty smallint NOT NULL,
  CONSTRAINT PK_OrderItems PRIMARY KEY (OrderId, Sku)
);
CREATE TABLE dbo.GuidKeyed(Id uniqueidentifier NOT NULL PRIMARY KEY, V int NULL, T time(3) NULL, O datetimeoffset NULL, F float NULL);
CREATE TABLE dbo.Counters(Id int NOT NULL PRIMARY KEY, Name nvarchar(50) NOT NULL);
CREATE TABLE dbo.Logs(Message nvarchar(400) NULL, At datetime NULL);
CREATE TABLE legacy.OldStuff(Id int PRIMARY KEY, Payload nvarchar(100));
GO
CREATE FUNCTION dbo.fn_OrderTotal(@CustomerId int) RETURNS money AS
BEGIN
  RETURN (SELECT SUM(Total) FROM sales.Orders WHERE CustomerId = @CustomerId);
END
GO
CREATE VIEW dbo.vCustomerOrders AS
SELECT c.Id, c.Name FROM dbo.Customers c
GO
CREATE PROCEDURE dbo.usp_Old AS SELECT 1;
GO
CREATE SYNONYM dbo.Cust FOR dbo.Customers_Old;
GO
SET IDENTITY_INSERT dbo.Customers ON;
INSERT dbo.Customers(Id, Code, Name, CreatedAt, IsActive, Balance, Fax) VALUES
(1,'C001',N'Nguyễn Văn A','2024-01-01 10:00:00.123',1,100.50,'123'),
(2,'C002',N'Trần Thị B (cũ)','2024-02-01',1,0,NULL),
(3,'C003',NULL,'2024-03-01',0,NULL,NULL),
(4,'C004',N'Sẽ bị xóa','2024-04-01',1,9,NULL);
SET IDENTITY_INSERT dbo.Customers OFF;
SET IDENTITY_INSERT sales.Orders ON;
INSERT sales.Orders(OrderId, CustomerId, OrderDate, Total, Note, Ts) VALUES
(1,1,'2024-01-05',150,N'Đơn 1','2024-01-05 08:00:00.997'),(2,1,'2024-01-06',25,NULL,NULL),(9,4,'2024-04-02',1,NULL,NULL);
SET IDENTITY_INSERT sales.Orders OFF;
INSERT dbo.Products(Sku, Name, Price, Tags, RowGuid) VALUES
(N'SKU-1',N'Bút bi',5,N'<t>a</t>','11111111-1111-1111-1111-111111111111'),
(N'SKU-9',N'Cũ',1,NULL,'99999999-2222-2222-2222-222222222222');
INSERT dbo.OrderItems VALUES (1,N'SKU-1',3),(9,N'SKU-9',1);
INSERT dbo.GuidKeyed VALUES ('6F9619FF-8B86-D011-B42D-00C04FC964FF',1,'10:00:00.123','2024-01-01 10:00:00 +07:00',1.5),
 ('00000000-0000-0000-0000-000000000001',20,NULL,NULL,0.1);
INSERT dbo.Counters VALUES (10,N'a'),(15,N'B');
INSERT dbo.Logs VALUES (N'x', '2024-01-01');
INSERT legacy.OldStuff VALUES (1,N'old');
GO
