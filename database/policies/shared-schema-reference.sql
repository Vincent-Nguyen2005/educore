-- Reference design for the proposed shared-schema target, NOT applied to the
-- existing database-per-tenant prototype. Run through a reviewed migration.
-- Deployment must create educore_app LOGIN with a secret manager, not here.
-- The migration role owns tables; educore_app must not own them, be superuser,
-- have BYPASSRLS, or be allowed to ALTER policy/table definitions.

CREATE TABLE IF NOT EXISTS public.students (
    tenant_id uuid NOT NULL,
    id uuid NOT NULL,
    student_number text NOT NULL,
    display_name text NOT NULL,
    PRIMARY KEY (tenant_id, id),
    UNIQUE (tenant_id, student_number)
);

CREATE TABLE IF NOT EXISTS public.courses (
    tenant_id uuid NOT NULL,
    id uuid NOT NULL,
    code text NOT NULL,
    title text NOT NULL,
    PRIMARY KEY (tenant_id, id),
    UNIQUE (tenant_id, code)
);

CREATE TABLE IF NOT EXISTS public.enrollments (
    tenant_id uuid NOT NULL,
    student_id uuid NOT NULL,
    course_id uuid NOT NULL,
    PRIMARY KEY (tenant_id, student_id, course_id),
    FOREIGN KEY (tenant_id, student_id) REFERENCES public.students (tenant_id, id),
    FOREIGN KEY (tenant_id, course_id) REFERENCES public.courses (tenant_id, id)
);

-- A missing/invalid UUID context evaluates to NULL; policies then deny rows.
-- The app must set this with set_config(..., true) inside EVERY transaction.
CREATE OR REPLACE FUNCTION public.current_tenant_id() RETURNS uuid
LANGUAGE sql STABLE AS $$
  SELECT CASE
    WHEN current_setting('app.tenant_id', true) ~
      '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
    THEN current_setting('app.tenant_id', true)::uuid
    ELSE NULL::uuid
  END
$$;

ALTER TABLE public.students ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.students FORCE ROW LEVEL SECURITY;
ALTER TABLE public.courses ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.courses FORCE ROW LEVEL SECURITY;
ALTER TABLE public.enrollments ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.enrollments FORCE ROW LEVEL SECURITY;

CREATE POLICY students_select ON public.students FOR SELECT TO educore_app
  USING (tenant_id = public.current_tenant_id());
CREATE POLICY students_insert ON public.students FOR INSERT TO educore_app
  WITH CHECK (tenant_id = public.current_tenant_id());
CREATE POLICY students_update ON public.students FOR UPDATE TO educore_app
  USING (tenant_id = public.current_tenant_id())
  WITH CHECK (tenant_id = public.current_tenant_id());
CREATE POLICY students_delete ON public.students FOR DELETE TO educore_app
  USING (tenant_id = public.current_tenant_id());

CREATE POLICY courses_select ON public.courses FOR SELECT TO educore_app
  USING (tenant_id = public.current_tenant_id());
CREATE POLICY courses_insert ON public.courses FOR INSERT TO educore_app
  WITH CHECK (tenant_id = public.current_tenant_id());
CREATE POLICY courses_update ON public.courses FOR UPDATE TO educore_app
  USING (tenant_id = public.current_tenant_id())
  WITH CHECK (tenant_id = public.current_tenant_id());
CREATE POLICY courses_delete ON public.courses FOR DELETE TO educore_app
  USING (tenant_id = public.current_tenant_id());

CREATE POLICY enrollments_select ON public.enrollments FOR SELECT TO educore_app
  USING (tenant_id = public.current_tenant_id());
CREATE POLICY enrollments_insert ON public.enrollments FOR INSERT TO educore_app
  WITH CHECK (tenant_id = public.current_tenant_id());
CREATE POLICY enrollments_update ON public.enrollments FOR UPDATE TO educore_app
  USING (tenant_id = public.current_tenant_id())
  WITH CHECK (tenant_id = public.current_tenant_id());
CREATE POLICY enrollments_delete ON public.enrollments FOR DELETE TO educore_app
  USING (tenant_id = public.current_tenant_id());

REVOKE ALL ON public.students, public.courses, public.enrollments FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE, DELETE ON public.students, public.courses,
  public.enrollments TO educore_app;

-- Application transaction pattern (parameter must come from validated server
-- tenant context, never directly from a client supplied tenant ID):
-- BEGIN;
-- SELECT set_config('app.tenant_id', '<validated-tenant-uuid>', true);
-- SELECT * FROM public.students; -- RLS applies even without WHERE tenant_id
-- COMMIT;
