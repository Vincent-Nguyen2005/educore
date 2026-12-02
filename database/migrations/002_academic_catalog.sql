-- Apply once after 001. New databases run both scripts from 01-init.sh.
BEGIN;
CREATE TABLE public.lecturers (
    "TenantId" uuid NOT NULL,
    "Id" uuid NOT NULL,
    "EmployeeNumber" varchar(64) NOT NULL,
    "FullName" varchar(200) NOT NULL,
    "Email" varchar(200) NOT NULL,
    "CreatedAt" timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY ("TenantId", "Id"),
    UNIQUE ("TenantId", "EmployeeNumber")
);
CREATE TABLE public.semesters (
    "TenantId" uuid NOT NULL,
    "Id" uuid NOT NULL,
    "Code" varchar(64) NOT NULL,
    "Name" varchar(200) NOT NULL,
    "StartsOn" date NOT NULL,
    "EndsOn" date NOT NULL,
    CONSTRAINT valid_semester_dates CHECK ("EndsOn" >= "StartsOn"),
    PRIMARY KEY ("TenantId", "Id"),
    UNIQUE ("TenantId", "Code")
);
ALTER TABLE public.lecturers ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.lecturers FORCE ROW LEVEL SECURITY;
ALTER TABLE public.semesters ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.semesters FORCE ROW LEVEL SECURITY;
CREATE POLICY lecturers_select ON public.lecturers FOR SELECT TO educore_app USING ("TenantId" = public.current_tenant_id());
CREATE POLICY lecturers_insert ON public.lecturers FOR INSERT TO educore_app WITH CHECK ("TenantId" = public.current_tenant_id());
CREATE POLICY lecturers_update ON public.lecturers FOR UPDATE TO educore_app USING ("TenantId" = public.current_tenant_id()) WITH CHECK ("TenantId" = public.current_tenant_id());
CREATE POLICY lecturers_delete ON public.lecturers FOR DELETE TO educore_app USING ("TenantId" = public.current_tenant_id());
CREATE POLICY semesters_select ON public.semesters FOR SELECT TO educore_app USING ("TenantId" = public.current_tenant_id());
CREATE POLICY semesters_insert ON public.semesters FOR INSERT TO educore_app WITH CHECK ("TenantId" = public.current_tenant_id());
CREATE POLICY semesters_update ON public.semesters FOR UPDATE TO educore_app USING ("TenantId" = public.current_tenant_id()) WITH CHECK ("TenantId" = public.current_tenant_id());
CREATE POLICY semesters_delete ON public.semesters FOR DELETE TO educore_app USING ("TenantId" = public.current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON public.lecturers, public.semesters TO educore_app;
COMMIT;
