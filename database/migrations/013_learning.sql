-- Learning features: class materials (file paths carry tenant_id), assignments with asynchronous plagiarism checks,
-- attendance (fed by the QR attendance plugin) and per-tenant at-risk rules. All tables FORCE RLS on tenant_id.
BEGIN;
CREATE TABLE public.class_materials (
  tenant_id uuid NOT NULL,
  id uuid NOT NULL,
  class_id uuid NOT NULL,
  title varchar(200) NOT NULL,
  kind varchar(16) NOT NULL CHECK (kind IN ('pdf','video','link')),
  url varchar(1000) NULL,
  file_name varchar(200) NULL,
  storage_path varchar(400) NULL,
  content_type varchar(100) NULL,
  size_bytes bigint NULL CHECK (size_bytes >= 0),
  created_by uuid NOT NULL,
  created_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (tenant_id, id),
  FOREIGN KEY (tenant_id, class_id) REFERENCES public.class_sections (tenant_id, id) ON DELETE CASCADE,
  CHECK (url IS NOT NULL OR storage_path IS NOT NULL),
  -- The stored path must live under the owning tenant's folder.
  CHECK (storage_path IS NULL OR storage_path LIKE tenant_id::text || '/%')
);
CREATE TABLE public.assignments (
  tenant_id uuid NOT NULL,
  id uuid NOT NULL,
  class_id uuid NOT NULL,
  title varchar(200) NOT NULL,
  description varchar(4000) NOT NULL DEFAULT '',
  due_at timestamptz NOT NULL,
  created_by uuid NOT NULL,
  created_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (tenant_id, id),
  FOREIGN KEY (tenant_id, class_id) REFERENCES public.class_sections (tenant_id, id) ON DELETE CASCADE
);
CREATE TABLE public.assignment_submissions (
  tenant_id uuid NOT NULL,
  id uuid NOT NULL,
  assignment_id uuid NOT NULL,
  student_id uuid NOT NULL,
  content text NOT NULL CHECK (length(content) BETWEEN 1 AND 20000),
  submitted_at timestamptz NOT NULL DEFAULT now(),
  plagiarism_status varchar(16) NOT NULL DEFAULT 'Pending' CHECK (plagiarism_status IN ('Pending','Checking','Done','Failed')),
  similarity numeric(5,2) NULL CHECK (similarity BETWEEN 0 AND 100),
  plagiarism_attempts integer NOT NULL DEFAULT 0,
  plagiarism_error varchar(200) NULL,
  checked_at timestamptz NULL,
  PRIMARY KEY (tenant_id, id),
  UNIQUE (tenant_id, assignment_id, student_id),
  FOREIGN KEY (tenant_id, assignment_id) REFERENCES public.assignments (tenant_id, id) ON DELETE CASCADE,
  FOREIGN KEY (tenant_id, student_id) REFERENCES public.students ("TenantId", "Id") ON DELETE CASCADE
);
CREATE INDEX assignment_submissions_pending ON public.assignment_submissions (tenant_id, submitted_at) WHERE plagiarism_status IN ('Pending','Checking');
CREATE TABLE public.attendance_sessions (
  tenant_id uuid NOT NULL,
  id uuid NOT NULL,
  class_id uuid NOT NULL,
  opened_by uuid NULL,
  opened_at timestamptz NOT NULL DEFAULT now(),
  expires_at timestamptz NOT NULL,
  PRIMARY KEY (tenant_id, id),
  FOREIGN KEY (tenant_id, class_id) REFERENCES public.class_sections (tenant_id, id) ON DELETE CASCADE
);
CREATE TABLE public.attendance_records (
  tenant_id uuid NOT NULL,
  session_id uuid NOT NULL,
  student_id uuid NOT NULL,
  checked_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (tenant_id, session_id, student_id),
  FOREIGN KEY (tenant_id, session_id) REFERENCES public.attendance_sessions (tenant_id, id) ON DELETE CASCADE,
  FOREIGN KEY (tenant_id, student_id) REFERENCES public.students ("TenantId", "Id") ON DELETE CASCADE
);
CREATE TABLE public.risk_rules (
  tenant_id uuid NOT NULL PRIMARY KEY,
  min_projected numeric(4,2) NOT NULL DEFAULT 4.0 CHECK (min_projected BETWEEN 0 AND 10),
  max_absence_pct numeric(5,2) NOT NULL DEFAULT 20 CHECK (max_absence_pct BETWEEN 0 AND 100),
  max_missing integer NOT NULL DEFAULT 2 CHECK (max_missing BETWEEN 1 AND 50),
  updated_at timestamptz NOT NULL DEFAULT now()
);
DO $$
DECLARE table_name text;
BEGIN
  FOREACH table_name IN ARRAY ARRAY['class_materials','assignments','assignment_submissions','attendance_sessions','attendance_records','risk_rules'] LOOP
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
