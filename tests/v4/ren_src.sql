IF DB_ID('RenSrc') IS NOT NULL BEGIN ALTER DATABASE RenSrc SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE RenSrc; END
GO
CREATE DATABASE RenSrc;
GO
USE RenSrc;
GO
SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON;
GO
CREATE TYPE dbo.Phone FROM varchar(20) NULL;
CREATE TYPE dbo.Email FROM varchar(150) NULL;                                   -- type mới
CREATE TYPE dbo.IdList AS TABLE (Id int NOT NULL PRIMARY KEY, Seq int NULL);     -- type đổi (thêm cột)
GO
CREATE TABLE dbo.Customer(
  ClientId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Client PRIMARY KEY,
  Name nvarchar(100) NOT NULL,
  Phone dbo.Phone NULL,
  CreatedAt datetime2(0) NOT NULL CONSTRAINT DF_Client_CreatedAt DEFAULT (sysdatetime())
);
ALTER TABLE dbo.Customer ADD Email dbo.Email NULL;
CREATE TABLE dbo.Product(
  ProductId int NOT NULL CONSTRAINT PK_Product PRIMARY KEY,
  ProductName nvarchar(200) NOT NULL,
  UnitPrice decimal(18,2) NOT NULL CONSTRAINT DF_Product_Price DEFAULT (0) CONSTRAINT CK_Product_Price CHECK (UnitPrice >= 0),
  ColA int NULL, ColB int NULL
);
CREATE INDEX IX_Product_Name ON dbo.Product(ProductName) INCLUDE (UnitPrice);
CREATE TABLE dbo.[Order](
  OrderId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Order PRIMARY KEY,
  ClientId int NOT NULL CONSTRAINT FK_Order_Client REFERENCES dbo.Customer(ClientId),
  ProductId int NOT NULL CONSTRAINT FK_Order_Product REFERENCES dbo.Product(ProductId),
  Qty int NOT NULL
);
CREATE TABLE dbo.AuditLog(Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AuditLog PRIMARY KEY, Msg nvarchar(200) NULL);
GO
CREATE PROCEDURE dbo.usp_GetProducts @ids dbo.IdList READONLY
AS SELECT p.* FROM dbo.Product p JOIN @ids i ON i.Id = p.ProductId;
GO
CREATE PROCEDURE dbo.usp_FindCustomer @email dbo.Email
AS SELECT * FROM dbo.Customer WHERE Email = @email;
GO
CREATE ROLE app_reader;
CREATE USER rpt WITHOUT LOGIN;
CREATE USER auditor WITHOUT LOGIN;
ALTER ROLE app_reader ADD MEMBER rpt;
GRANT SELECT ON SCHEMA::dbo TO app_reader;
DENY DELETE ON dbo.[Order] TO app_reader;
GRANT EXECUTE ON dbo.usp_FindCustomer TO app_reader;
GRANT SELECT ON dbo.AuditLog TO auditor;
GRANT INSERT ON dbo.AuditLog TO auditor;
EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'Khách hàng', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'Customer';
EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'Tên sản phẩm', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'Product', @level2type=N'COLUMN', @level2name=N'ProductName';
EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'Đơn giá', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'Product', @level2type=N'COLUMN', @level2name=N'UnitPrice';
EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'Nhật ký', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'AuditLog';
EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'Tìm khách theo email', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'PROCEDURE', @level1name=N'usp_FindCustomer';
GO
