/*
  Creates the read-only SQL login that the reporting assistant runs every query through.

  Run it in SQLCMD mode as an administrator (the Windows account that installed SQL Server),
  passing two variables. setup\Setup-Database.ps1 does this for you:

    sqlcmd -S localhost\SQLEXPRESS -E -C -b -i Database\create_readonly_login.sql
           -v DatabaseName=AdventureWorks -v ReaderPassword=<password>

  What t2s_reader can do:
  - SELECT the 19 tables in Business rule 1, and nothing else.
  - Not see payment, contact or pay columns, even on those tables (Business rule 13).
  - Not write anything, not read HumanResources, and not browse the system catalogs.

  Keep the hidden-column lists below in step with Assistant:HiddenColumns in appsettings.json.
  Safe to run again: it resets the password and reapplies the permissions.
*/
SET NOCOUNT ON;
USE [master];
GO

IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N't2s_reader')
    CREATE LOGIN [t2s_reader] WITH PASSWORD = N'$(ReaderPassword)',
        DEFAULT_DATABASE = [$(DatabaseName)], CHECK_POLICY = ON, CHECK_EXPIRATION = OFF;
ELSE
    ALTER LOGIN [t2s_reader] WITH PASSWORD = N'$(ReaderPassword)';
GO

USE [$(DatabaseName)];
GO

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N't2s_reader')
    CREATE USER [t2s_reader] FOR LOGIN [t2s_reader];
GO

-- No writes, ever (Business rule 12).
ALTER ROLE [db_denydatawriter] ADD MEMBER [t2s_reader];
GO

-- Read access to the allowed tables only (Business rule 1). The login is NOT in db_datareader.
GRANT SELECT ON OBJECT::Sales.SalesOrderHeader              TO [t2s_reader];
GRANT SELECT ON OBJECT::Sales.SalesOrderDetail              TO [t2s_reader];
GRANT SELECT ON OBJECT::Sales.Customer                      TO [t2s_reader];
GRANT SELECT ON OBJECT::Sales.Store                         TO [t2s_reader];
GRANT SELECT ON OBJECT::Sales.SalesTerritory                TO [t2s_reader];
GRANT SELECT ON OBJECT::Sales.SalesPerson                   TO [t2s_reader];
GRANT SELECT ON OBJECT::Sales.SalesReason                   TO [t2s_reader];
GRANT SELECT ON OBJECT::Sales.SalesOrderHeaderSalesReason   TO [t2s_reader];
GRANT SELECT ON OBJECT::Sales.SpecialOffer                  TO [t2s_reader];
GRANT SELECT ON OBJECT::Production.Product                  TO [t2s_reader];
GRANT SELECT ON OBJECT::Production.ProductSubcategory       TO [t2s_reader];
GRANT SELECT ON OBJECT::Production.ProductCategory          TO [t2s_reader];
GRANT SELECT ON OBJECT::Production.ProductInventory         TO [t2s_reader];
GRANT SELECT ON OBJECT::Production.Location                 TO [t2s_reader];
GRANT SELECT ON OBJECT::Person.Person                       TO [t2s_reader];
GRANT SELECT ON OBJECT::Person.Address                      TO [t2s_reader];
GRANT SELECT ON OBJECT::Person.StateProvince                TO [t2s_reader];
GRANT SELECT ON OBJECT::Person.CountryRegion                TO [t2s_reader];
GRANT SELECT ON OBJECT::Purchasing.ShipMethod               TO [t2s_reader];
GO

-- Columns that stay hidden even on allowed tables (Business rule 13).
DENY SELECT ON OBJECT::Sales.SalesOrderHeader (CreditCardID, CreditCardApprovalCode)                TO [t2s_reader];
DENY SELECT ON OBJECT::Person.Person (NameStyle, EmailPromotion, AdditionalContactInfo, Demographics) TO [t2s_reader];
DENY SELECT ON OBJECT::Person.Address (AddressLine1, AddressLine2, PostalCode, SpatialLocation)      TO [t2s_reader];
DENY SELECT ON OBJECT::Sales.SalesPerson (Bonus, CommissionPct)                                     TO [t2s_reader];
DENY SELECT ON OBJECT::Sales.Store (Demographics)                                                   TO [t2s_reader];
GO

-- Off-limits areas, denied outright so a later GRANT elsewhere can't open them by accident.
DENY SELECT ON SCHEMA::HumanResources      TO [t2s_reader];
DENY SELECT ON OBJECT::Sales.CreditCard       TO [t2s_reader];
DENY SELECT ON OBJECT::Sales.PersonCreditCard TO [t2s_reader];
DENY SELECT ON OBJECT::Person.Password        TO [t2s_reader];
DENY SELECT ON OBJECT::Person.EmailAddress    TO [t2s_reader];
DENY SELECT ON OBJECT::Person.PersonPhone     TO [t2s_reader];

-- No browsing the database's own structure (guardrail G4).
DENY SELECT ON SCHEMA::sys                 TO [t2s_reader];
DENY SELECT ON SCHEMA::INFORMATION_SCHEMA  TO [t2s_reader];
GO

PRINT 't2s_reader is ready: read-only, allowed tables only.';
GO
