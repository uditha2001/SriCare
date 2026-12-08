\set ON_ERROR_STOP on
\getenv identity_password IDENTITY_DB_PASSWORD
\getenv customer_password CUSTOMER_DB_PASSWORD
\getenv core_password CORE_DB_PASSWORD
\getenv payment_password PAYMENT_DB_PASSWORD
\getenv notification_password NOTIFICATION_DB_PASSWORD

CREATE TEMP TABLE service_databases (role_name name, database_name name, role_password text NOT NULL CHECK (length(role_password) >= 16));
INSERT INTO service_databases VALUES
    ('sricare_identity', 'sricare_identity_db', :'identity_password'),
    ('sricare_customer', 'sricare_customer_db', :'customer_password'),
    ('sricare_core', 'sricare_core_db', :'core_password'),
    ('sricare_payment', 'sricare_payment_db', :'payment_password'),
    ('sricare_notification', 'sricare_notification_db', :'notification_password');

SELECT format('CREATE ROLE %I LOGIN', role_name)
FROM service_databases WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = role_name)
\gexec

SELECT format('ALTER ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS PASSWORD %L', role_name, role_password)
FROM service_databases
\gexec

-- Revoke cross-service access before allowing service roles to connect.
SELECT format('CREATE DATABASE %I OWNER %I', database_name, role_name)
FROM service_databases WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = database_name)
\gexec

SELECT format('ALTER DATABASE %I OWNER TO %I', database_name, role_name)
FROM service_databases
\gexec

SELECT format('REVOKE ALL ON DATABASE %I FROM PUBLIC', datname)
FROM pg_database WHERE datname IN ('postgres', 'template0', 'template1', current_user)
   OR datname IN (SELECT database_name FROM service_databases)
\gexec

SELECT format('REVOKE ALL ON DATABASE %I FROM %I', d.datname, service.role_name)
FROM pg_database d CROSS JOIN service_databases service
WHERE d.datname IN ('postgres', 'template0', 'template1', current_user)
   OR (d.datname IN (SELECT database_name FROM service_databases) AND d.datname <> service.database_name)
\gexec

DROP TABLE service_databases;

