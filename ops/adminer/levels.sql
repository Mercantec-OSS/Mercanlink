-- Once per server after roles.sql. Supply the same four psql booleans.
-- Set each new password separately with \password. Never grant ownership
-- or developer membership to the read-only account on DEV.
\set ON_ERROR_STOP on
BEGIN;
\if :dev
CREATE ROLE ml_web_dev_read LOGIN CONNECTION LIMIT 12;
GRANT CONNECT ON DATABASE appdb TO ml_web_dev_read;
GRANT pg_read_all_data TO ml_web_dev_read;
ALTER ROLE ml_web_dev_read SET default_transaction_read_only = on;
ALTER ROLE ml_web_dev_read SET statement_timeout = '20s';
\elif :prod
CREATE ROLE ml_web_prod_edit LOGIN CONNECTION LIMIT 12;
GRANT CONNECT, TEMP ON DATABASE appdb TO ml_web_prod_edit;
GRANT USAGE ON SCHEMA public TO ml_web_prod_edit;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO ml_web_prod_edit;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO ml_web_prod_edit;
ALTER DEFAULT PRIVILEGES FOR ROLE ml_owner IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO ml_web_prod_edit;
ALTER DEFAULT PRIVILEGES FOR ROLE ml_owner IN SCHEMA public
    GRANT USAGE, SELECT ON SEQUENCES TO ml_web_prod_edit;
ALTER ROLE ml_web_prod_edit SET statement_timeout = '20s';
\elif :demo
CREATE ROLE ml_web_demo_edit LOGIN CONNECTION LIMIT 12;
GRANT CONNECT, TEMP ON DATABASE pg_demo TO ml_web_demo_edit;
GRANT USAGE ON SCHEMA public TO ml_web_demo_edit;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO ml_web_demo_edit;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO ml_web_demo_edit;
ALTER DEFAULT PRIVILEGES FOR ROLE demo_user IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO ml_web_demo_edit;
ALTER DEFAULT PRIVILEGES FOR ROLE demo_user IN SCHEMA public
    GRANT USAGE, SELECT ON SEQUENCES TO ml_web_demo_edit;
ALTER ROLE ml_web_demo_edit SET statement_timeout = '20s';
\elif :lab
-- Postgres Lab grants privileges inside each booking as the booking owner.
-- No access to its management database or membership of the booking role.
CREATE ROLE ml_web_lab_edit LOGIN CONNECTION LIMIT 12;
ALTER ROLE ml_web_lab_edit SET statement_timeout = '20s';
\else
\quit
\endif
COMMIT;
