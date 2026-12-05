-- Academic structure for the demo scope: class sections (course + semester + lecturer), enrolment, gradebook
-- components, multiple-choice questions and auto-graded exam scores. New tables use snake_case and tenant_id
-- (same convention as admin_audit_log); new columns on existing tables keep that table's PascalCase.
BEGIN;
CREATE TABLE public.class_sections (
  tenant_id uuid NOT NULL,
  id uuid NOT NULL,
  course_id uuid NOT NULL,
  semester_id uuid NOT NULL,
  lecturer_id uuid NULL,
  code varchar(64) NOT NULL,
  name varchar(200) NOT NULL,
  created_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (tenant_id, id),
  UNIQUE (tenant_id, code),
  FOREIGN KEY (tenant_id, course_id) REFERENCES public.courses ("TenantId", "Id"),
  FOREIGN KEY (tenant_id, semester_id) REFERENCES public.semesters ("TenantId", "Id"),
  FOREIGN KEY (tenant_id, lecturer_id) REFERENCES public.lecturers ("TenantId", "Id")
);
CREATE TABLE public.enrollments (
  tenant_id uuid NOT NULL,
  class_id uuid NOT NULL,
  student_id uuid NOT NULL,
  enrolled_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (tenant_id, class_id, student_id),
  FOREIGN KEY (tenant_id, class_id) REFERENCES public.class_sections (tenant_id, id) ON DELETE CASCADE,
  FOREIGN KEY (tenant_id, student_id) REFERENCES public.students ("TenantId", "Id") ON DELETE CASCADE
);
CREATE INDEX enrollments_student ON public.enrollments (tenant_id, student_id);
CREATE TABLE public.class_grades (
  tenant_id uuid NOT NULL,
  class_id uuid NOT NULL,
  student_id uuid NOT NULL,
  attendance numeric(4,2) NULL CHECK (attendance BETWEEN 0 AND 10),
  midterm numeric(4,2) NULL CHECK (midterm BETWEEN 0 AND 10),
  final numeric(4,2) NULL CHECK (final BETWEEN 0 AND 10),
  updated_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (tenant_id, class_id, student_id),
  FOREIGN KEY (tenant_id, class_id, student_id) REFERENCES public.enrollments (tenant_id, class_id, student_id) ON DELETE CASCADE
);

ALTER TABLE public.exams ADD COLUMN "ClassId" uuid NULL;
ALTER TABLE public.exams ADD COLUMN "DurationMinutes" integer NOT NULL DEFAULT 60 CHECK ("DurationMinutes" BETWEEN 1 AND 600);
ALTER TABLE public.exams ADD COLUMN "Published" boolean NOT NULL DEFAULT true;
ALTER TABLE public.exams ADD CONSTRAINT exams_class_fk FOREIGN KEY ("TenantId", "ClassId") REFERENCES public.class_sections (tenant_id, id);
ALTER TABLE public.questions ADD COLUMN "Options" jsonb NOT NULL DEFAULT '[]';
ALTER TABLE public.questions ADD COLUMN "CorrectAnswer" varchar(64) NULL;
ALTER TABLE public.questions ADD COLUMN "Multiple" boolean NOT NULL DEFAULT false;
ALTER TABLE public.questions ADD COLUMN "Points" numeric(5,2) NOT NULL DEFAULT 1 CHECK ("Points" > 0);
ALTER TABLE public.exam_submissions ADD COLUMN "Score" numeric(6,2) NULL;
ALTER TABLE public.exam_submissions ADD COLUMN "MaxScore" numeric(6,2) NULL;

DO $$
DECLARE table_name text;
BEGIN
  FOREACH table_name IN ARRAY ARRAY['class_sections','enrollments','class_grades'] LOOP
    EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY', table_name);
    EXECUTE format('ALTER TABLE public.%I FORCE ROW LEVEL SECURITY', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR SELECT TO educore_app USING (tenant_id = public.current_tenant_id())', table_name || '_select', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR INSERT TO educore_app WITH CHECK (tenant_id = public.current_tenant_id())', table_name || '_insert', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR UPDATE TO educore_app USING (tenant_id = public.current_tenant_id()) WITH CHECK (tenant_id = public.current_tenant_id())', table_name || '_update', table_name);
    EXECUTE format('CREATE POLICY %I ON public.%I FOR DELETE TO educore_app USING (tenant_id = public.current_tenant_id())', table_name || '_delete', table_name);
    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON public.%I TO educore_app', table_name);
  END LOOP;
END $$;
COMMIT;
