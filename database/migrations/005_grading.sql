-- Tenant-scoped immutable formula versions and result snapshots.
BEGIN;
CREATE TABLE public.grading_formulas (
  "TenantId" uuid NOT NULL, "Version" integer NOT NULL,
  "AttendanceWeight" numeric(5,2) NOT NULL, "MidtermWeight" numeric(5,2) NOT NULL,
  "FinalWeight" numeric(5,2) NOT NULL, "Published" boolean NOT NULL DEFAULT false,
  "CreatedAt" timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY ("TenantId", "Version"),
  CHECK ("Version" > 0),
  CHECK ("AttendanceWeight" >= 0 AND "MidtermWeight" >= 0 AND "FinalWeight" >= 0
    AND "AttendanceWeight" + "MidtermWeight" + "FinalWeight" = 100)
);
CREATE UNIQUE INDEX grading_one_published ON public.grading_formulas ("TenantId") WHERE "Published";
CREATE TABLE public.grading_audit (
  "TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "Version" integer NOT NULL,
  "Action" varchar(32) NOT NULL, "ActorId" uuid NOT NULL,
  "CreatedAt" timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY ("TenantId", "Id"),
  FOREIGN KEY ("TenantId", "Version") REFERENCES public.grading_formulas ("TenantId", "Version")
);
CREATE TABLE public.grade_results (
  "TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "StudentId" uuid NOT NULL,
  "FormulaVersion" integer NOT NULL, "Attendance" numeric(5,2) NOT NULL,
  "Midterm" numeric(5,2) NOT NULL, "Final" numeric(5,2) NOT NULL,
  "Total" numeric(5,2) NOT NULL, "CreatedAt" timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY ("TenantId", "Id"),
  FOREIGN KEY ("TenantId", "StudentId") REFERENCES public.students ("TenantId", "Id"),
  FOREIGN KEY ("TenantId", "FormulaVersion") REFERENCES public.grading_formulas ("TenantId", "Version"),
  CHECK ("Attendance" BETWEEN 0 AND 10 AND "Midterm" BETWEEN 0 AND 10 AND "Final" BETWEEN 0 AND 10)
);
DO $$
DECLARE table_name text;
BEGIN
  FOREACH table_name IN ARRAY ARRAY['grading_formulas','grading_audit','grade_results'] LOOP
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
