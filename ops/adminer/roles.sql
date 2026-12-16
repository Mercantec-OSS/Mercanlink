-- Run once per instance as its local DBA, then use psql \password for each login.
-- No website login has server administration privileges.
\set ON_ERROR_STOP on
BEGIN;
\if :lab
CREATE ROLE ml_web_catalog LOGIN CONNECTION LIMIT 10;
GRANT CONNECT ON DATABASE postgres TO ml_web_catalog;
CREATE ROLE ml_web_lab LOGIN CONNECTION LIMIT 12;
GRANT pg_read_all_data TO ml_web_lab;
ALTER ROLE ml_web_lab SET default_transaction_read_only = on;
ALTER ROLE ml_web_lab SET statement_timeout = '60s';
CREATE SCHEMA ml_portal;
REVOKE ALL ON SCHEMA ml_portal FROM PUBLIC;
CREATE VIEW ml_portal.inventory AS
    SELECT d.oid::bigint AS db_oid, d.datname::text AS db_name, b.display_name AS label
    FROM pg_catalog.pg_database d JOIN lab_admin.bookings b ON b.name=d.datname
    WHERE b.ready AND b.closed_at IS NULL AND NOT d.datistemplate AND d.datallowconn
      AND d.datname <> 'postgres' AND pg_catalog.pg_get_userbyid(d.datdba)=b.name;
GRANT USAGE ON SCHEMA ml_portal TO ml_web_catalog;
GRANT SELECT ON ml_portal.inventory TO ml_web_catalog;
SELECT format('GRANT CONNECT ON DATABASE %I TO ml_web_lab',db_name) FROM ml_portal.inventory \gexec
\elif :demo
CREATE ROLE ml_web_demo LOGIN CONNECTION LIMIT 12;
GRANT CONNECT ON DATABASE pg_demo TO ml_web_demo;
GRANT USAGE ON SCHEMA public TO ml_web_demo;
GRANT SELECT ON ALL TABLES IN SCHEMA public TO ml_web_demo;
ALTER DEFAULT PRIVILEGES FOR ROLE demo_user IN SCHEMA public GRANT SELECT ON TABLES TO ml_web_demo;
ALTER ROLE ml_web_demo SET default_transaction_read_only = on;
ALTER ROLE ml_web_demo SET statement_timeout = '60s';
\elif :dev
CREATE ROLE ml_web_dev LOGIN CONNECTION LIMIT 12 IN ROLE ml_owner;
ALTER ROLE ml_web_dev IN DATABASE appdb SET role=ml_owner;
\elif :prod
CREATE ROLE ml_web_prod LOGIN CONNECTION LIMIT 12 IN ROLE ml_developers;
ALTER ROLE ml_web_prod SET default_transaction_read_only = on;
ALTER ROLE ml_web_prod SET statement_timeout = '60s';
\else
\quit
\endif
COMMIT;
