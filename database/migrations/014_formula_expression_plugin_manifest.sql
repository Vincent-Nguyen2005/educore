-- P2: expression-based grading formulas and dynamically registered plugin manifests.
BEGIN;
ALTER TABLE public.grading_formulas ADD COLUMN "Expression" varchar(500) NULL;
-- Weight-only versions keep the "sum = 100" rule; expression versions are validated by the application parser.
DO $$
DECLARE c record;
BEGIN
  FOR c IN SELECT conname FROM pg_constraint WHERE conrelid = 'public.grading_formulas'::regclass AND contype = 'c'
           AND pg_get_constraintdef(oid) LIKE '%AttendanceWeight%' LOOP
    EXECUTE format('ALTER TABLE public.grading_formulas DROP CONSTRAINT %I', c.conname);
  END LOOP;
  FOR c IN SELECT conname FROM pg_constraint WHERE conrelid = 'public.plugin_catalog'::regclass AND contype = 'c'
           AND pg_get_constraintdef(oid) LIKE '%ExtensionPoint%' LOOP
    EXECUTE format('ALTER TABLE public.plugin_catalog DROP CONSTRAINT %I', c.conname);
  END LOOP;
END $$;
ALTER TABLE public.grading_formulas ADD CONSTRAINT grading_formulas_weights_or_expression CHECK (
  "AttendanceWeight" >= 0 AND "MidtermWeight" >= 0 AND "FinalWeight" >= 0 AND
  ("Expression" IS NOT NULL OR "AttendanceWeight" + "MidtermWeight" + "FinalWeight" = 100));
ALTER TABLE public.plugin_catalog ADD COLUMN "BaseUrl" varchar(200) NULL;
ALTER TABLE public.plugin_catalog ADD COLUMN "Permissions" varchar(300) NULL;
ALTER TABLE public.plugin_catalog ADD COLUMN "RegisteredAt" timestamptz NULL;
ALTER TABLE public.plugin_catalog ADD CONSTRAINT plugin_catalog_extension_point CHECK
  ("ExtensionPoint" IN ('submission.accepted','grading.formula','dashboard.widget','attendance.session'));
COMMIT;
