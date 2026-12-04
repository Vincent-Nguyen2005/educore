-- Approved provider catalog is control-plane data; installations and deliveries are tenant-scoped.
BEGIN;
CREATE TABLE public.plugin_catalog (
  "Id" varchar(64) PRIMARY KEY,
  "Version" varchar(32) NOT NULL,
  "ExtensionPoint" varchar(64) NOT NULL,
  "EndpointKey" varchar(64) NOT NULL,
  "Permission" varchar(64) NOT NULL,
  "MinCoreVersion" integer NOT NULL,
  "Approved" boolean NOT NULL DEFAULT false,
  CHECK ("ExtensionPoint" IN ('submission.accepted','grading.formula','dashboard.widget'))
);
CREATE TABLE public.tenant_plugins (
  "TenantId" uuid NOT NULL, "PluginId" varchar(64) NOT NULL,
  "State" varchar(16) NOT NULL CHECK ("State" IN ('Installed','Enabled','Disabled','Uninstalled')),
  "InstalledAt" timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY ("TenantId", "PluginId"),
  FOREIGN KEY ("PluginId") REFERENCES public.plugin_catalog ("Id")
);
CREATE TABLE public.plugin_deliveries (
  "TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "ReceiptId" uuid NOT NULL,
  "PluginId" varchar(64) NOT NULL, "Status" varchar(16) NOT NULL DEFAULT 'Pending',
  "Attempts" integer NOT NULL DEFAULT 0, "NextAttemptAt" timestamptz NOT NULL DEFAULT now(),
  "LastError" varchar(200) NULL, "CompletedAt" timestamptz NULL,
  PRIMARY KEY ("TenantId", "Id"),
  UNIQUE ("TenantId", "ReceiptId", "PluginId"),
  FOREIGN KEY ("TenantId", "ReceiptId") REFERENCES public.submission_receipts ("TenantId", "Id"),
  FOREIGN KEY ("TenantId", "PluginId") REFERENCES public.tenant_plugins ("TenantId", "PluginId"),
  CHECK ("Status" IN ('Pending','Retry','Delivered','Skipped','Dead'))
);
CREATE INDEX plugin_delivery_pending ON public.plugin_deliveries ("NextAttemptAt") WHERE "Status" IN ('Pending','Retry');
CREATE TABLE public.plugin_audit (
  "TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "PluginId" varchar(64) NOT NULL,
  "Action" varchar(32) NOT NULL, "ActorId" uuid NOT NULL,
  "CreatedAt" timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY ("TenantId", "Id"),
  FOREIGN KEY ("TenantId", "PluginId") REFERENCES public.tenant_plugins ("TenantId", "PluginId")
);
INSERT INTO public.plugin_catalog ("Id","Version","ExtensionPoint","EndpointKey","Permission","MinCoreVersion","Approved")
VALUES ('notification','1.0.0','submission.accepted','notification','receipt.read',1,false);
REVOKE ALL ON public.plugin_catalog FROM PUBLIC;
GRANT SELECT ON public.plugin_catalog TO educore_app;
DO $$
DECLARE table_name text;
BEGIN
  FOREACH table_name IN ARRAY ARRAY['tenant_plugins','plugin_deliveries','plugin_audit'] LOOP
    EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY', table_name);
    EXECUTE format('ALTER TABLE public.%I FORCE ROW LEVEL SECURITY', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR SELECT TO educore_app USING ("TenantId" = public.current_tenant_id())', table_name || '_select', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR INSERT TO educore_app WITH CHECK ("TenantId" = public.current_tenant_id())', table_name || '_insert', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR UPDATE TO educore_app USING ("TenantId" = public.current_tenant_id()) WITH CHECK ("TenantId" = public.current_tenant_id())', table_name || '_update', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR DELETE TO educore_app USING ("TenantId" = public.current_tenant_id())', table_name || '_delete', table_name);
    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON public.%I TO educore_app', table_name);
  END LOOP;
END $$;
COMMIT;
