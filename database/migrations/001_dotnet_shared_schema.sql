-- EduCore .NET schema v1. Executed by PostgreSQL init for a NEW database only.
-- The existing Python databases/volume are not changed.
CREATE TABLE public.app_users (
    "TenantId" uuid NOT NULL,
    "Id" uuid NOT NULL,
    "Email" varchar(200) NOT NULL,
    "PasswordHash" varchar(500) NOT NULL,
    "Role" varchar(32) NOT NULL,
    "Active" boolean NOT NULL DEFAULT true,
    PRIMARY KEY ("TenantId", "Id"),
    UNIQUE ("TenantId", "Email")
);
CREATE TABLE public.students (
    "TenantId" uuid NOT NULL,
    "Id" uuid NOT NULL,
    "StudentNumber" varchar(64) NOT NULL,
    "FullName" varchar(200) NOT NULL,
    "CreatedAt" timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY ("TenantId", "Id"),
    UNIQUE ("TenantId", "StudentNumber")
);
CREATE TABLE public.courses (
    "TenantId" uuid NOT NULL,
    "Id" uuid NOT NULL,
    "Code" varchar(64) NOT NULL,
    "Title" varchar(200) NOT NULL,
    "CreatedAt" timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY ("TenantId", "Id"),
    UNIQUE ("TenantId", "Code")
);

CREATE FUNCTION public.current_tenant_id() RETURNS uuid
LANGUAGE sql STABLE AS $$
    SELECT nullif(current_setting('app.tenant_id', true), '')::uuid
$$;

ALTER TABLE public.app_users ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.app_users FORCE ROW LEVEL SECURITY;
ALTER TABLE public.students ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.students FORCE ROW LEVEL SECURITY;
ALTER TABLE public.courses ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.courses FORCE ROW LEVEL SECURITY;

CREATE POLICY app_users_select ON public.app_users FOR SELECT TO educore_app USING ("TenantId" = public.current_tenant_id());
CREATE POLICY app_users_insert ON public.app_users FOR INSERT TO educore_app WITH CHECK ("TenantId" = public.current_tenant_id());
CREATE POLICY app_users_update ON public.app_users FOR UPDATE TO educore_app USING ("TenantId" = public.current_tenant_id()) WITH CHECK ("TenantId" = public.current_tenant_id());
CREATE POLICY app_users_delete ON public.app_users FOR DELETE TO educore_app USING ("TenantId" = public.current_tenant_id());
CREATE POLICY students_select ON public.students FOR SELECT TO educore_app USING ("TenantId" = public.current_tenant_id());
CREATE POLICY students_insert ON public.students FOR INSERT TO educore_app WITH CHECK ("TenantId" = public.current_tenant_id());
CREATE POLICY students_update ON public.students FOR UPDATE TO educore_app USING ("TenantId" = public.current_tenant_id()) WITH CHECK ("TenantId" = public.current_tenant_id());
CREATE POLICY students_delete ON public.students FOR DELETE TO educore_app USING ("TenantId" = public.current_tenant_id());
CREATE POLICY courses_select ON public.courses FOR SELECT TO educore_app USING ("TenantId" = public.current_tenant_id());
CREATE POLICY courses_insert ON public.courses FOR INSERT TO educore_app WITH CHECK ("TenantId" = public.current_tenant_id());
CREATE POLICY courses_update ON public.courses FOR UPDATE TO educore_app USING ("TenantId" = public.current_tenant_id()) WITH CHECK ("TenantId" = public.current_tenant_id());
CREATE POLICY courses_delete ON public.courses FOR DELETE TO educore_app USING ("TenantId" = public.current_tenant_id());

REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO educore_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON public.app_users, public.students, public.courses TO educore_app;
