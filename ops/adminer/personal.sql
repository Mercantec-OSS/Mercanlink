-- Run as the local DBA in postgres with psql -v cluster=dev|prod|demo|lab.
-- The issuer never has CREATEROLE, membership of application roles, or a
-- route to any database except postgres. Only SCRAM verifiers cross this API.
\set ON_ERROR_STOP on
BEGIN;
DO $$
BEGIN
    IF current_database() <> 'postgres' THEN RAISE EXCEPTION 'Use postgres'; END IF;
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname='ml_studio_issuer') THEN
        CREATE ROLE ml_studio_issuer NOLOGIN NOINHERIT CONNECTION LIMIT 6;
    END IF;
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname='ml_studio_clients') THEN
        CREATE ROLE ml_studio_clients NOLOGIN;
    END IF;
END $$;
GRANT CONNECT ON DATABASE postgres TO ml_studio_issuer;
CREATE SCHEMA IF NOT EXISTS studio AUTHORIZATION postgres;
REVOKE ALL ON SCHEMA studio FROM PUBLIC;
CREATE TABLE IF NOT EXISTS studio.instance(
    singleton boolean PRIMARY KEY CHECK(singleton), cluster text NOT NULL CHECK(cluster IN ('dev','prod','lab','demo'))
);
INSERT INTO studio.instance VALUES(true, :'cluster') ON CONFLICT DO NOTHING;
SELECT 1 / count(*) FROM studio.instance WHERE cluster=:'cluster';
CREATE TABLE IF NOT EXISTS studio.logins(
    login text PRIMARY KEY CHECK(login ~ '^ds_[0-9a-f]{32}$'),
    role_id oid UNIQUE NOT NULL, db_name text NOT NULL, target text NOT NULL, writable boolean NOT NULL,
    enabled boolean NOT NULL, booking_owner uuid
);
REVOKE ALL ON ALL TABLES IN SCHEMA studio FROM PUBLIC, ml_studio_issuer;

CREATE OR REPLACE FUNCTION studio.check_target(p_db text, p_target text)
RETURNS uuid LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
DECLARE
    cluster_name text := (SELECT cluster FROM studio.instance);
    owner_id uuid;
BEGIN
    IF cluster_name = 'lab' THEN
        SELECT b.owner_sub INTO owner_id
        FROM ml_portal.inventory i JOIN lab_admin.bookings b ON b.name=i.db_name
        WHERE i.db_name=p_db AND p_target='lab-'||i.db_oid
          AND b.ready AND b.closed_at IS NULL AND NOT b.owner_change_pending
          AND i.db_name ~ '^[a-z][a-z0-9_]{1,62}$' AND i.db_name <> 'postgres';
        IF FOUND THEN RETURN owner_id; END IF;
    ELSIF p_target = cluster_name AND (
        (cluster_name IN ('dev','prod') AND p_db='appdb') OR
        (cluster_name='demo' AND p_db='pg_demo')
    ) THEN
        RETURN NULL;
    END IF;
    RAISE EXCEPTION 'Unknown or inactive target' USING ERRCODE='28000';
END $$;

CREATE OR REPLACE FUNCTION studio.issue(p_login text, p_db text, p_target text, p_edit boolean,
                                        p_verifier text, p_until timestamptz)
RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE
    cluster_name text := (SELECT cluster FROM studio.instance);
    entry studio.logins%ROWTYPE;
    owner_id uuid;
    access_role text;
BEGIN
    IF p_login IS NULL OR p_login !~ '^ds_[0-9a-f]{32}$' OR p_edit IS NULL
       OR p_until IS NULL OR p_until <= now() OR p_until > now()+interval '6 minutes'
       OR p_verifier IS NULL OR p_verifier !~ '^SCRAM-SHA-256\$4096:[A-Za-z0-9+/]{22}==\$[A-Za-z0-9+/]{43}=:[A-Za-z0-9+/]{43}=$'
    THEN RAISE EXCEPTION 'Invalid login parameters' USING ERRCODE='28000'; END IF;
    owner_id := studio.check_target(p_db,p_target);
    SELECT * INTO entry FROM studio.logins WHERE login=p_login FOR UPDATE;
    IF FOUND THEN
        IF entry.db_name<>p_db OR entry.target<>p_target OR entry.writable<>p_edit OR
           NOT EXISTS (SELECT FROM pg_roles WHERE oid=entry.role_id AND rolname=p_login
               AND NOT (rolsuper OR rolcreaterole OR rolcreatedb OR rolreplication OR rolbypassrls))
        THEN RAISE EXCEPTION 'Login identity mismatch' USING ERRCODE='28000'; END IF;
        IF entry.booking_owner IS DISTINCT FROM owner_id AND entry.enabled THEN
            RAISE EXCEPTION 'Booking changed' USING ERRCODE='28000';
        END IF;
    ELSE
        -- Never reuse a pre-existing, unregistered PostgreSQL account.
        EXECUTE format('CREATE ROLE %I NOLOGIN NOINHERIT CONNECTION LIMIT 8',p_login);
        INSERT INTO studio.logins
            SELECT p_login,oid,p_db,p_target,p_edit,false,owner_id FROM pg_roles WHERE rolname=p_login;
        EXECUTE format('GRANT ml_studio_clients TO %I WITH INHERIT FALSE, SET FALSE',p_login);
        IF cluster_name='lab' THEN
            -- HBA samerole matches only this booking, without any owner rights.
            EXECUTE format('GRANT %I TO %I WITH INHERIT FALSE, SET FALSE',p_db,p_login);
            EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I',p_db,p_login);
        END IF;
        IF cluster_name='dev' AND p_edit THEN
            EXECUTE format('GRANT ml_owner TO %I WITH INHERIT TRUE, SET TRUE',p_login);
        ELSE
            -- Reuse the portal ACLs, never the web passwords or SET ROLE.
            access_role := CASE WHEN cluster_name='lab' AND NOT p_edit THEN 'pg_read_all_data'
                WHEN cluster_name='dev' THEN 'ml_web_dev_read'
                ELSE 'ml_web_'||cluster_name||CASE WHEN p_edit THEN '_edit' ELSE '' END END;
            EXECUTE format('GRANT %I TO %I WITH INHERIT TRUE, SET FALSE',access_role,p_login);
        END IF;
        EXECUTE format('ALTER ROLE %I SET statement_timeout=''60s''',p_login);
        EXECUTE format('ALTER ROLE %I SET idle_in_transaction_session_timeout=''60s''',p_login);
        IF NOT p_edit THEN
            EXECUTE format('ALTER ROLE %I SET default_transaction_read_only=on',p_login);
        END IF;
    END IF;
    EXECUTE format('ALTER ROLE %I LOGIN PASSWORD %L VALID UNTIL %L',p_login,p_verifier,p_until);
    UPDATE studio.logins SET enabled=true,booking_owner=owner_id WHERE login=p_login;
END $$;

CREATE OR REPLACE FUNCTION studio.renew(p_login text, p_until timestamptz)
RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE entry studio.logins%ROWTYPE;
BEGIN
    SELECT * INTO entry FROM studio.logins WHERE login=p_login AND enabled FOR UPDATE;
    IF NOT FOUND OR p_until IS NULL OR p_until<=now() OR p_until>now()+interval '6 minutes'
       OR NOT EXISTS (SELECT FROM pg_roles WHERE oid=entry.role_id AND rolname=p_login AND rolcanlogin
            AND NOT (rolsuper OR rolcreaterole OR rolcreatedb OR rolreplication OR rolbypassrls))
    THEN RAISE EXCEPTION 'Inactive login' USING ERRCODE='28000'; END IF;
    IF studio.check_target(entry.db_name,entry.target) IS DISTINCT FROM entry.booking_owner THEN
        RAISE EXCEPTION 'Booking changed' USING ERRCODE='28000';
    END IF;
    EXECUTE format('ALTER ROLE %I VALID UNTIL %L',p_login,p_until);
END $$;

CREATE OR REPLACE FUNCTION studio.disable(p_login text)
RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE entry studio.logins%ROWTYPE;
BEGIN
    SELECT * INTO entry FROM studio.logins WHERE login=p_login FOR UPDATE;
    IF NOT FOUND THEN RETURN; END IF;
    IF EXISTS (SELECT FROM pg_roles WHERE oid=entry.role_id AND rolname=p_login AND NOT rolsuper) THEN
        EXECUTE format('ALTER ROLE %I NOLOGIN PASSWORD NULL',p_login);
        PERFORM pg_terminate_backend(pid,1000) FROM pg_stat_activity
            WHERE usesysid=entry.role_id AND backend_type='client backend';
    END IF;
    UPDATE studio.logins SET enabled=false WHERE login=p_login;
END $$;
REVOKE ALL ON ALL FUNCTIONS IN SCHEMA studio FROM PUBLIC;
GRANT USAGE ON SCHEMA studio TO ml_studio_issuer;
GRANT EXECUTE ON FUNCTION studio.issue(text,text,text,boolean,text,timestamptz),
    studio.renew(text,timestamptz),studio.disable(text) TO ml_studio_issuer;
COMMIT;
