-- Run with: psql -v ON_ERROR_STOP=1 -U postgres -d educore_net -f /tests/rls-dotnet.sql
-- Existing records from integration-dotnet.ps1 provide one or more students per tenant.
BEGIN;
SET LOCAL ROLE educore_app;
SELECT set_config('app.tenant_id', '11111111-1111-4111-8111-111111111111', true);
DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM public.students WHERE "TenantId" = '22222222-2222-4222-8222-222222222222') THEN
    RAISE EXCEPTION 'SELECT leaked tenant B';
  END IF;
  IF EXISTS (SELECT 1 FROM public.lecturers WHERE "TenantId" = '22222222-2222-4222-8222-222222222222') THEN
    RAISE EXCEPTION 'Lecturers SELECT leaked tenant B';
  END IF;
  IF EXISTS (SELECT 1 FROM public.semesters WHERE "TenantId" = '22222222-2222-4222-8222-222222222222') THEN
    RAISE EXCEPTION 'Semesters SELECT leaked tenant B';
  END IF;
END $$;
UPDATE public.students SET "FullName" = 'RLS temporary update';
DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM public.students WHERE "TenantId" = '22222222-2222-4222-8222-222222222222') THEN
    RAISE EXCEPTION 'UPDATE leaked tenant B';
  END IF;
END $$;
DELETE FROM public.students;
DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM public.students) THEN
    RAISE EXCEPTION 'DELETE did not affect only visible rows';
  END IF;
END $$;
ROLLBACK;

BEGIN;
SET LOCAL ROLE educore_app;
DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM public.students) THEN RAISE EXCEPTION 'Missing context returned rows'; END IF;
  IF EXISTS (SELECT 1 FROM public.lecturers) THEN RAISE EXCEPTION 'Missing context returned lecturers'; END IF;
  IF EXISTS (SELECT 1 FROM public.semesters) THEN RAISE EXCEPTION 'Missing context returned semesters'; END IF;
END $$;
ROLLBACK;

BEGIN;
SET LOCAL ROLE educore_app;
SELECT set_config('app.tenant_id', '11111111-1111-4111-8111-111111111111', true);
DO $$
BEGIN
  BEGIN
    INSERT INTO public.students ("TenantId", "Id", "StudentNumber", "FullName", "CreatedAt")
    VALUES ('22222222-2222-4222-8222-222222222222', gen_random_uuid(), 'forbidden', 'forbidden', now());
    RAISE EXCEPTION 'INSERT cross tenant unexpectedly succeeded';
  EXCEPTION WHEN insufficient_privilege THEN NULL;
  END;
  BEGIN
    UPDATE public.students SET "TenantId" = '22222222-2222-4222-8222-222222222222';
    RAISE EXCEPTION 'UPDATE tenant ID unexpectedly succeeded';
  EXCEPTION WHEN insufficient_privilege THEN NULL;
  END;
END $$;
ROLLBACK;

DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'educore_app'
             AND (rolbypassrls OR rolsuper OR rolcreatedb OR rolcreaterole)) THEN
    RAISE EXCEPTION 'Application role has privileged attributes';
  END IF;
  IF NOT EXISTS (SELECT 1 FROM public.students WHERE "TenantId" = '22222222-2222-4222-8222-222222222222') THEN
    RAISE EXCEPTION 'Tenant B record missing after rollback';
  END IF;
END $$;
