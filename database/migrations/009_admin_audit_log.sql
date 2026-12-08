-- Tenant-scoped admin audit trail (FORCE RLS) and a display name for the tenant registry.
BEGIN;
ALTER TABLE public.tenant_registry ADD COLUMN IF NOT EXISTS "DisplayName" varchar(200) NULL;
UPDATE public.tenant_registry SET "DisplayName" = 'Trường Đại học A' WHERE "Slug" = 'a' AND "DisplayName" IS NULL;
UPDATE public.tenant_registry SET "DisplayName" = 'Trường Đại học B' WHERE "Slug" = 'b' AND "DisplayName" IS NULL;

CREATE TABLE public.admin_audit_log (
  id bigint GENERATED ALWAYS AS IDENTITY,
  tenant_id uuid NOT NULL,
  user_id uuid NOT NULL,
  action varchar(64) NOT NULL,
  target varchar(200) NOT NULL,
  payload_json jsonb NOT NULL DEFAULT '{}'::jsonb,
  created_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (tenant_id, id),
  FOREIGN KEY (tenant_id, user_id) REFERENCES public.app_users ("TenantId", "Id")
);
CREATE INDEX admin_audit_log_recent ON public.admin_audit_log (tenant_id, created_at DESC, id DESC);
ALTER TABLE public.admin_audit_log ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.admin_audit_log FORCE ROW LEVEL SECURITY;
CREATE POLICY admin_audit_log_select ON public.admin_audit_log FOR SELECT TO educore_app USING (tenant_id = public.current_tenant_id());
CREATE POLICY admin_audit_log_insert ON public.admin_audit_log FOR INSERT TO educore_app WITH CHECK (tenant_id = public.current_tenant_id());
-- Audit rows are append-only for the application: UPDATE/DELETE policies deny every row.
CREATE POLICY admin_audit_log_update ON public.admin_audit_log FOR UPDATE TO educore_app USING (false) WITH CHECK (false);
CREATE POLICY admin_audit_log_delete ON public.admin_audit_log FOR DELETE TO educore_app USING (false);
GRANT SELECT, INSERT ON public.admin_audit_log TO educore_app;
GRANT USAGE ON SEQUENCE public.admin_audit_log_id_seq TO educore_app;
COMMIT;
