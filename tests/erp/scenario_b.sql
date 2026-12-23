-- Kịch bản B: thay đổi tăng dần trên Source sau khi 2 bên đã đồng bộ
USE ErpSrc;
GO
SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SET ARITHABORT ON; SET ANSI_WARNINGS ON; SET CONCAT_NULL_YIELDS_NULL ON; SET ANSI_PADDING ON;
GO
-- 1) Đổi kiểu cột mà indexed view (SCHEMABINDING) đang tham chiếu
DROP INDEX CX_vOrderSummary ON sales.vOrderSummary;
DROP VIEW sales.vCustomerRevenue;
DROP VIEW sales.vOrderSummary;
DROP INDEX IX_Line_Product ON sales.OrderLine;
ALTER TABLE sales.OrderLine ALTER COLUMN UnitPrice decimal(19,4) NOT NULL;
CREATE INDEX IX_Line_Product ON sales.OrderLine(ProductId) INCLUDE (Qty, UnitPrice);
GO
CREATE VIEW sales.vOrderSummary WITH SCHEMABINDING
AS
SELECT o.OrderId, o.OrderNo, o.CustomerId, COUNT_BIG(*) AS Lines, SUM(l.Qty * l.UnitPrice) AS Amount
FROM sales.[Order] o JOIN sales.OrderLine l ON l.OrderId = o.OrderId
GROUP BY o.OrderId, o.OrderNo, o.CustomerId
GO
CREATE UNIQUE CLUSTERED INDEX CX_vOrderSummary ON sales.vOrderSummary(OrderId);
CREATE INDEX IX_vOrderSummary_Cust ON sales.vOrderSummary(CustomerId) INCLUDE (Amount);
GO
CREATE VIEW sales.vCustomerRevenue
AS
SELECT c.CustomerId, c.Name, ISNULL(SUM(v.Amount), 0) AS Revenue, COUNT(v.OrderId) AS Orders
FROM sales.Customer c LEFT JOIN sales.vOrderSummary v ON v.CustomerId = c.CustomerId
GROUP BY c.CustomerId, c.Name
GO
-- 2) Đổi kiểu khóa chính được nhiều FK tham chiếu (Warehouse -> Stock -> Shipment, có columnstore)
ALTER TABLE sales.Shipment DROP CONSTRAINT FK_Ship_Stock;
ALTER TABLE inv.Stock DROP CONSTRAINT FK_Stock_Wh;
DROP INDEX NCCI_Stock ON inv.Stock;
ALTER TABLE inv.Stock DROP CONSTRAINT PK_Stock;
ALTER TABLE inv.Warehouse DROP CONSTRAINT PK_Warehouse;
ALTER TABLE inv.Warehouse ALTER COLUMN WhCode varchar(6) NOT NULL;
ALTER TABLE inv.Stock ALTER COLUMN WhCode varchar(6) NOT NULL;
ALTER TABLE sales.Shipment ALTER COLUMN WhCode varchar(6) NOT NULL;
ALTER TABLE inv.Warehouse ADD CONSTRAINT PK_Warehouse PRIMARY KEY (WhCode);
ALTER TABLE inv.Stock ADD CONSTRAINT PK_Stock PRIMARY KEY (WhCode, ProductId);
ALTER TABLE inv.Stock ADD CONSTRAINT FK_Stock_Wh FOREIGN KEY (WhCode) REFERENCES inv.Warehouse(WhCode) ON UPDATE CASCADE;
CREATE NONCLUSTERED COLUMNSTORE INDEX NCCI_Stock ON inv.Stock(WhCode, ProductId, Qty);
ALTER TABLE sales.Shipment WITH NOCHECK ADD CONSTRAINT FK_Ship_Stock FOREIGN KEY (WhCode, ProductId) REFERENCES inv.Stock(WhCode, ProductId);
ALTER TABLE sales.Shipment NOCHECK CONSTRAINT FK_Ship_Stock;
UPDATE inv.Warehouse SET WhCode = 'HCM001' WHERE WhCode = 'HCM1';   -- ON UPDATE CASCADE sang Stock
UPDATE sales.Shipment SET WhCode = 'HCM001' WHERE WhCode = 'HCM1';
INSERT inv.Warehouse VALUES ('CT0001', N'Kho Cần Thơ');
-- 3) Đổi hành vi FK, index
ALTER TABLE sales.Customer DROP CONSTRAINT FK_Cust_Rep;
ALTER TABLE sales.Customer ADD CONSTRAINT FK_Cust_Rep FOREIGN KEY (SalesRepId) REFERENCES hr.Employee(EmpId);
DROP INDEX IX_Emp_Manager ON hr.Employee;
CREATE INDEX IX_Customer_Name ON sales.Customer(Name) INCLUDE (TaxCode);
CREATE UNIQUE INDEX UX_Order_Cust_No ON sales.[Order](CustomerId, OrderNo) WITH (IGNORE_DUP_KEY = ON);
-- 4) Bỏ cột, thêm cột NOT NULL có default, thêm bảng con có FK composite
ALTER TABLE sales.Shipment DROP COLUMN ShippedAt;
ALTER TABLE sales.Customer ADD Tier tinyint NOT NULL CONSTRAINT DF_Customer_Tier DEFAULT (1) CONSTRAINT CK_Customer_Tier CHECK (Tier BETWEEN 1 AND 3);
GO
CREATE TABLE sales.OrderLineDiscount(
  OrderId bigint NOT NULL, [LineNo] int NOT NULL, Pct decimal(5,2) NOT NULL CONSTRAINT CK_Disc_Pct CHECK (Pct BETWEEN 0 AND 100),
  CONSTRAINT PK_OrderLineDiscount PRIMARY KEY (OrderId, [LineNo]),
  CONSTRAINT FK_Disc_Line FOREIGN KEY (OrderId, [LineNo]) REFERENCES sales.OrderLine(OrderId, [LineNo]) ON DELETE CASCADE);
INSERT sales.OrderLineDiscount SELECT TOP (500) OrderId, [LineNo], 5 FROM sales.OrderLine WHERE [LineNo] = 1 ORDER BY OrderId;
UPDATE sales.Customer SET Tier = 2 WHERE CustomerId % 10 = 0;
GO
-- 5) Function mới + proc mới phụ thuộc, sửa proc cũ
CREATE FUNCTION sales.fn_LineNet(@Qty int, @Price decimal(19,4), @Pct decimal(5,2)) RETURNS decimal(19,4)
WITH SCHEMABINDING
AS BEGIN RETURN @Qty * @Price * (100 - ISNULL(@Pct, 0)) / 100; END
GO
CREATE PROCEDURE sales.usp_OrderNet @OrderId bigint
AS
SELECT l.OrderId, l.[LineNo], sales.fn_LineNet(l.Qty, l.UnitPrice, d.Pct) AS Net
FROM sales.OrderLine l LEFT JOIN sales.OrderLineDiscount d ON d.OrderId = l.OrderId AND d.[LineNo] = l.[LineNo]
WHERE l.OrderId = @OrderId ORDER BY l.[LineNo];
GO
ALTER PROCEDURE sales.usp_TopCustomers @Top int = 10, @Tier tinyint = NULL
AS
SELECT TOP (@Top) r.CustomerId, r.Name, r.Revenue, r.Orders
FROM sales.vCustomerRevenue r JOIN sales.Customer c ON c.CustomerId = r.CustomerId
WHERE @Tier IS NULL OR c.Tier = @Tier
ORDER BY r.Revenue DESC, r.CustomerId;
GO
DISABLE TRIGGER sales.trg_OrderLine_Total ON sales.OrderLine;
GO
