IF DB_ID('RenTgt') IS NOT NULL BEGIN ALTER DATABASE RenTgt SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE RenTgt; END
GO
CREATE DATABASE RenTgt;
GO
USE RenTgt;
GO
SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON;
GO
CREATE TYPE dbo.Phone FROM varchar(20) NULL;
CREATE TYPE dbo.IdList AS TABLE (Id int NOT NULL PRIMARY KEY);
GO
-- bảng sẽ được đổi tên Client -> Customer (cùng cấu trúc)
CREATE TABLE dbo.Client(
  ClientId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Client PRIMARY KEY,
  Name nvarchar(100) NOT NULL,
  Phone dbo.Phone NULL,
  CreatedAt datetime2(0) NOT NULL CONSTRAINT DF_Client_CreatedAt DEFAULT (sysdatetime())
);
-- cột sẽ đổi tên: ProdName -> ProductName, Price -> UnitPrice
CREATE TABLE dbo.Product(
  ProductId int NOT NULL CONSTRAINT PK_Product PRIMARY KEY,
  ProdName nvarchar(200) NOT NULL,
  Price decimal(18,2) NOT NULL CONSTRAINT DF_Product_Price DEFAULT (0) CONSTRAINT CK_Product_Price CHECK (Price >= 0),
  Col1 int NULL, Col2 int NULL
);
CREATE INDEX IX_Product_Name ON dbo.Product(ProdName) INCLUDE (Price);
CREATE TABLE dbo.[Order](
  OrderId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Order PRIMARY KEY,
  ClientId int NOT NULL CONSTRAINT FK_Order_Client REFERENCES dbo.Client(ClientId),
  ProductId int NOT NULL CONSTRAINT FK_Order_Product REFERENCES dbo.Product(ProductId),
  Qty int NOT NULL
);
-- bảng sẽ bị rebuild (thêm IDENTITY) – có quyền GRANT cần được giữ
CREATE TABLE dbo.AuditLog(Id int NOT NULL CONSTRAINT PK_AuditLog PRIMARY KEY, Msg nvarchar(200) NULL);
GO
CREATE PROCEDURE dbo.usp_GetProducts @ids dbo.IdList READONLY
AS SELECT p.* FROM dbo.Product p JOIN @ids i ON i.Id = p.ProductId;
GO
CREATE USER auditor WITHOUT LOGIN;
GRANT SELECT ON dbo.AuditLog TO auditor;
GRANT INSERT ON dbo.AuditLog TO auditor;
EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'Khách hàng (cũ)', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'Client';
EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'Tên SP', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'Product', @level2type=N'COLUMN', @level2name=N'ProdName';
EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'Nhật ký', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'AuditLog';
GO
SET IDENTITY_INSERT dbo.Client ON;
INSERT dbo.Client(ClientId, Name, Phone, CreatedAt) SELECT TOP (500) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), CONCAT(N'Khách ', ROW_NUMBER() OVER (ORDER BY (SELECT 1))), '0901234567', '2025-01-01' FROM sys.all_objects;
SET IDENTITY_INSERT dbo.Client OFF;
INSERT dbo.Product(ProductId, ProdName, Price, Col1, Col2) SELECT TOP (200) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), CONCAT(N'Sản phẩm ', ROW_NUMBER() OVER (ORDER BY (SELECT 1))), 1000, 1, 2 FROM sys.all_objects;
INSERT dbo.[Order](ClientId, ProductId, Qty) SELECT (n % 500) + 1, (n % 200) + 1, 1 FROM (SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) n FROM sys.all_objects a CROSS JOIN sys.all_objects b) x;
INSERT dbo.AuditLog VALUES (1, N'a'), (2, N'b');
GO
