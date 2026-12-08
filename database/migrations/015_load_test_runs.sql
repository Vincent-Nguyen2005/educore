-- Load-demo runs (QA-01 panel). Progress and the final ADR-009 verdict live in PostgreSQL, shared by every API replica,
-- instead of a file on one container's mount. Tenant-scoped with FORCE RLS like every other tenant table.
-- The application role can INSERT and UPDATE its own tenant's runs (the load generator writes as educore_app with
-- app.tenant_id set) but never DELETE them, so scripts/reset-demo-data.ps1 (which runs as educore_app) cannot remove
-- the latest run.
BEGIN;
CREATE TABLE public.load_test_runs (
  tenant_id uuid NOT NULL,
  run_id varchar(32) NOT NULL,
  status varchar(16) NOT NULL CHECK (status IN ('preparing', 'running', 'complete', 'failed')),
  count integer NOT NULL CHECK (count BETWEEN 1 AND 100000),
  seconds integer NOT NULL CHECK (seconds BETWEEN 1 AND 3600),
  passed boolean NULL,
  snapshot jsonb NOT NULL,
  started_at timestamptz NOT NULL,
  updated_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (tenant_id, run_id),
  CHECK (octet_length(snapshot::text) <= 65536)
);
CREATE INDEX load_test_runs_latest ON public.load_test_runs (tenant_id, updated_at DESC);
ALTER TABLE public.load_test_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.load_test_runs FORCE ROW LEVEL SECURITY;
CREATE POLICY load_test_runs_select ON public.load_test_runs FOR SELECT TO educore_app USING (tenant_id = public.current_tenant_id());
CREATE POLICY load_test_runs_insert ON public.load_test_runs FOR INSERT TO educore_app WITH CHECK (tenant_id = public.current_tenant_id());
CREATE POLICY load_test_runs_update ON public.load_test_runs FOR UPDATE TO educore_app
  USING (tenant_id = public.current_tenant_id()) WITH CHECK (tenant_id = public.current_tenant_id());
-- Runs are evidence: the application can never delete them.
CREATE POLICY load_test_runs_delete ON public.load_test_runs FOR DELETE TO educore_app USING (false);
GRANT SELECT, INSERT, UPDATE ON public.load_test_runs TO educore_app;
COMMIT;
