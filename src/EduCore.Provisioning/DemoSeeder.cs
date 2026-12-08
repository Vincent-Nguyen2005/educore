using System.Text.Json;
using EduCore.Api;
using Npgsql;
using NpgsqlTypes;

/// <summary>
/// Idempotent demo reset for tenants a and b. Connects as the unprivileged application role (educore_app, no
/// BYPASSRLS) and sets app.tenant_id inside one transaction per tenant, so every DELETE/INSERT below can only reach
/// the tenant being reset. The append-only admin_audit_log is never deleted (the role has no DELETE grant on it).
/// Passwords come from the environment and are never written to disk by this tool.
/// </summary>
public static class DemoSeeder
{
    private static readonly string[] FamilyNames = ["Nguyễn", "Trần", "Lê", "Phạm", "Hoàng", "Huỳnh", "Phan", "Vũ", "Võ", "Đặng", "Bùi", "Đỗ", "Hồ", "Ngô", "Dương", "Lý"];
    private static readonly string[] MiddleNames = ["Văn", "Thị", "Minh", "Thanh", "Ngọc", "Quốc", "Hữu", "Thu", "Gia", "Bảo", "Đức", "Khánh"];
    private static readonly string[] GivenNames = ["An", "Bình", "Chi", "Dũng", "Giang", "Hà", "Hải", "Hạnh", "Hiếu", "Hoa", "Hùng", "Huy", "Khoa", "Lan", "Linh",
        "Long", "Mai", "Minh", "Nam", "Ngân", "Nhung", "Phong", "Phúc", "Quân", "Quỳnh", "Sơn", "Tâm", "Thảo", "Trang", "Tú", "Tuấn", "Vy", "Yến"];

    private sealed record Q(string Prompt, string[] Options, string Correct);
    private sealed record TenantPlan(string Slug, string StudentPrefix, (string Code, string Title)[] Courses,
        (string Number, string Name, string Email)[] Lecturers, decimal[] Weights, Q[] OpenExam, Q[] ClosedExam, int Seed)
    {
        // Formula v1 per tenant as a safe expression (P2). Same weights as the QA-04 sample; B adds a final-exam floor.
        public string Expression => Slug == "a" ? "0.2*CC + 0.3*GK + 0.5*CK" : "CK < 3 ? 0 : 0.1*CC + 0.3*GK + 0.6*CK";
    }

    private static readonly TenantPlan[] Plans =
    [
        new("a", "2102",
            [("INT2204", "Lập trình hướng đối tượng"), ("INT2210", "Cấu trúc dữ liệu và giải thuật"), ("INT3306", "Phát triển ứng dụng Web")],
            [("GV001", "TS. Nguyễn Văn Hùng", "gv.hung@a.edu.vn"), ("GV002", "ThS. Trần Thị Mai", "gv.mai@a.edu.vn"), ("GV003", "PGS.TS. Lê Quốc Bảo", "gv.bao@a.edu.vn")],
            [20m, 30m, 50m],
            [
                new("Tính chất nào cho phép một lớp con ghi đè phương thức của lớp cha?", ["Đóng gói", "Đa hình", "Trừu tượng", "Kế thừa bội"], "B"),
                new("Từ khóa nào trong Java dùng để kế thừa một lớp?", ["implements", "extends", "inherits", "super"], "B"),
                new("Những thành phần nào thuộc về một lớp? (chọn nhiều)", ["Thuộc tính", "Phương thức", "Gói (package)", "Hàm khởi tạo"], "A,B,D"),
                new("Phạm vi truy cập nào chỉ cho phép truy cập trong cùng lớp?", ["public", "protected", "private", "default"], "C"),
                new("Lớp trừu tượng (abstract class) có thể:", ["Được khởi tạo trực tiếp", "Chứa phương thức trừu tượng", "Không có hàm khởi tạo nào", "Chỉ chứa hằng số"], "B"),
                new("Interface trong Java 8+ có thể chứa: (chọn nhiều)", ["Phương thức default", "Phương thức static", "Biến thể hiện", "Hàm khởi tạo"], "A,B"),
                new("Nạp chồng (overloading) là:", ["Cùng tên, khác tham số", "Cùng chữ ký ở lớp con", "Đổi kiểu trả về", "Ẩn thuộc tính lớp cha"], "A"),
                new("Mẫu thiết kế nào đảm bảo chỉ có một thể hiện của lớp?", ["Factory", "Observer", "Singleton", "Adapter"], "C"),
                new("Đóng gói (encapsulation) giúp:", ["Tăng tốc chương trình", "Che giấu dữ liệu và kiểm soát truy cập", "Giảm số lớp", "Bỏ kiểm tra kiểu"], "B"),
                new("Quan hệ 'has-a' giữa hai lớp được gọi là:", ["Kế thừa", "Kết hợp (composition)", "Đa hình", "Nạp chồng"], "B"),
            ],
            [
                new("Độ phức tạp tìm kiếm nhị phân trên mảng đã sắp xếp là:", ["O(n)", "O(log n)", "O(n log n)", "O(1)"], "B"),
                new("Cấu trúc nào hoạt động theo nguyên tắc LIFO?", ["Hàng đợi", "Ngăn xếp", "Danh sách liên kết", "Cây"], "B"),
                new("Thuật toán sắp xếp nào ổn định? (chọn nhiều)", ["Merge sort", "Quick sort", "Insertion sort", "Heap sort"], "A,C"),
                new("Duyệt cây nhị phân tìm kiếm theo thứ tự nào cho dãy tăng dần?", ["Tiền thứ tự", "Trung thứ tự", "Hậu thứ tự", "Theo mức"], "B"),
                new("Bảng băm xử lý đụng độ bằng:", ["Chaining", "Đệ quy", "Quay lui", "Chia để trị"], "A"),
            ], 2026),
        new("b", "B23",
            [("MAT1093", "Đại số tuyến tính"), ("ECO2001", "Kinh tế vi mô"), ("INT1006", "Tin học cơ sở")],
            [("CB101", "TS. Phạm Thu Hà", "gv.ha@b.edu.vn"), ("CB102", "ThS. Võ Minh Tuấn", "gv.tuan@b.edu.vn"), ("CB103", "TS. Đặng Ngọc Lan", "gv.lan@b.edu.vn")],
            // QA-04 sample 8/7/9 must give 8,3 for B. 10/40/50 gives 8,1, so B uses 10/30/60 (0,8 + 2,1 + 5,4 = 8,3).
            [10m, 30m, 60m],
            [
                new("Định thức của ma trận đơn vị cấp n bằng:", ["0", "1", "n", "-1"], "B"),
                new("Ma trận A khả nghịch khi và chỉ khi:", ["det(A) = 0", "det(A) ≠ 0", "A vuông", "A đối xứng"], "B"),
                new("Phép toán nào luôn xác định với hai ma trận cùng cỡ? (chọn nhiều)", ["Cộng", "Trừ", "Nhân", "Chia"], "A,B"),
                new("Hạng của ma trận 0 bằng:", ["0", "1", "Số hàng", "Không xác định"], "A"),
                new("Vectơ riêng ứng với trị riêng λ thỏa:", ["Av = λv, v ≠ 0", "Av = 0", "A = λI", "det(A) = λ"], "A"),
                new("Hệ phương trình tuyến tính thuần nhất luôn có:", ["Vô nghiệm", "Nghiệm tầm thường", "Đúng một nghiệm khác 0", "Hai nghiệm"], "B"),
                new("Ma trận chuyển vị của tích (AB)ᵀ bằng:", ["AᵀBᵀ", "BᵀAᵀ", "AB", "BA"], "B"),
                new("Những tập nào là không gian con của ℝ³? (chọn nhiều)", ["{0}", "Mặt phẳng qua gốc", "Đường thẳng không qua gốc", "ℝ³"], "A,B,D"),
                new("Số chiều của không gian ℝⁿ là:", ["1", "n", "n²", "2n"], "B"),
                new("Ma trận vuông cấp 2 có tối đa bao nhiêu trị riêng phân biệt?", ["1", "2", "3", "4"], "B"),
            ],
            [
                new("Đường cầu thường dốc xuống vì:", ["Quy luật cung", "Quy luật cầu", "Chi phí cố định", "Thuế"], "B"),
                new("Hàng hóa thay thế khi giá tăng thì cầu hàng thay thế:", ["Giảm", "Tăng", "Không đổi", "Bằng 0"], "B"),
                new("Yếu tố nào làm dịch chuyển đường cầu? (chọn nhiều)", ["Thu nhập", "Thị hiếu", "Giá của chính hàng hóa", "Giá hàng liên quan"], "A,B,D"),
                new("Độ co giãn của cầu theo giá lớn hơn 1 gọi là:", ["Cầu co giãn", "Cầu kém co giãn", "Cầu hoàn toàn không co giãn", "Đơn vị"], "A"),
                new("Điểm cân bằng thị trường là nơi:", ["Cung = Cầu", "Giá cao nhất", "Chi phí thấp nhất", "Lợi nhuận bằng 0"], "A"),
            ], 2027),
    ];

    public static async Task RunAsync(string[] slugs)
    {
        var appPassword = Required("EDUCORE_SEED_DB_PASSWORD");
        var lecturerPassword = Required("EDUCORE_SEED_LECTURER_PASSWORD");
        var studentPassword = Required("EDUCORE_SEED_STUDENT_PASSWORD");
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = Environment.GetEnvironmentVariable("EDUCORE_SEED_DB_HOST") ?? "127.0.0.1", Port = 5434,
            Database = "educore_net", Username = "educore_app", Password = appPassword
        };
        await using var db = new NpgsqlConnection(builder.ConnectionString);
        await db.OpenAsync();
        foreach (var plan in Plans.Where(p => slugs.Length == 0 || slugs.Contains(p.Slug)))
        {
            var tenantId = await TenantId(db, plan.Slug);
            await using var tx = await db.BeginTransactionAsync();
            await Exec(db, tx, "SELECT set_config('app.tenant_id', @t, true)", ("t", tenantId.ToString()));
            var deleted = await Clear(db, tx);
            var summary = await Seed(db, tx, plan, tenantId, lecturerPassword, studentPassword);
            await tx.CommitAsync();
            Console.WriteLine($"RESET tenant={plan.Slug} deletedRows={deleted} {summary}");
        }
    }

    private static string Required(string name) => Environment.GetEnvironmentVariable(name) is { Length: >= 12 } value
        ? value : throw new InvalidOperationException($"{name} (>= 12 characters) is required");

    private static async Task<Guid> TenantId(NpgsqlConnection db, string slug)
    {
        await using var cmd = new NpgsqlCommand("SELECT \"Id\" FROM public.tenant_registry WHERE \"Slug\" = @s AND \"State\" = 'Active'", db);
        cmd.Parameters.AddWithValue("s", slug);
        return await cmd.ExecuteScalarAsync() is Guid id ? id : throw new InvalidOperationException($"Tenant {slug} is not active");
    }

    // Order respects foreign keys. Every statement is unqualified: FORCE RLS limits it to the current tenant.
    internal static readonly string[] ClearStatements =
    [
        "DELETE FROM public.class_materials", "DELETE FROM public.assignment_submissions", "DELETE FROM public.assignments",
        "DELETE FROM public.attendance_records", "DELETE FROM public.attendance_sessions", "DELETE FROM public.risk_rules",
        "DELETE FROM public.plugin_deliveries", "DELETE FROM public.plugin_audit", "DELETE FROM public.tenant_plugins",
        "DELETE FROM public.submission_outbox", "DELETE FROM public.submission_receipts", "DELETE FROM public.exam_submissions",
        "DELETE FROM public.exam_attempts", "DELETE FROM public.questions", "DELETE FROM public.exams",
        "DELETE FROM public.class_grades", "DELETE FROM public.enrollments", "DELETE FROM public.class_sections",
        "DELETE FROM public.grade_results", "DELETE FROM public.grading_audit", "DELETE FROM public.grading_formulas",
        // Staff accounts that appear in the immutable audit trail are kept (and re-activated by the seed below).
        "UPDATE public.app_users SET \"StudentId\" = NULL, \"Active\" = false WHERE \"StudentId\" IS NOT NULL AND EXISTS (SELECT 1 FROM public.admin_audit_log l WHERE l.user_id = app_users.\"Id\")",
        "DELETE FROM public.app_users u WHERE u.\"Role\" <> 'TenantAdmin' AND NOT EXISTS (SELECT 1 FROM public.admin_audit_log l WHERE l.user_id = u.\"Id\")",
        "DELETE FROM public.students", "DELETE FROM public.lecturers", "DELETE FROM public.courses", "DELETE FROM public.semesters",
    ];

    private static async Task<int> Clear(NpgsqlConnection db, NpgsqlTransaction tx)
    {
        var total = 0;
        foreach (var sql in ClearStatements) total += await Exec(db, tx, sql);
        return total;
    }

    private static string StudentName(int i, int seed) =>
        $"{FamilyNames[(i * 7 + seed) % FamilyNames.Length]} {MiddleNames[(i * 5 + seed) % MiddleNames.Length]} {GivenNames[(i * 13 + seed) % GivenNames.Length]}";

    private static async Task<string> Seed(NpgsqlConnection db, NpgsqlTransaction tx, TenantPlan plan, Guid t, string lecturerPassword, string studentPassword)
    {
        var random = new Random(plan.Seed);
        var now = DateTimeOffset.UtcNow;
        var semesterId = Guid.NewGuid();
        await Exec(db, tx, "INSERT INTO public.semesters (\"TenantId\",\"Id\",\"Code\",\"Name\",\"StartsOn\",\"EndsOn\") VALUES (@t,@id,'HK1-2026-2027','Học kỳ 1 năm học 2026–2027',@s,@e)",
            ("t", t), ("id", semesterId), ("s", new DateOnly(2026, 9, 7)), ("e", new DateOnly(2027, 1, 17)));
        var courseIds = new List<Guid>();
        foreach (var (code, title) in plan.Courses)
        {
            var id = Guid.NewGuid(); courseIds.Add(id);
            await Exec(db, tx, "INSERT INTO public.courses (\"TenantId\",\"Id\",\"Code\",\"Title\") VALUES (@t,@id,@c,@n)", ("t", t), ("id", id), ("c", code), ("n", title));
        }
        var lecturerIds = new List<Guid>();
        foreach (var (number, name, email) in plan.Lecturers)
        {
            var id = Guid.NewGuid(); lecturerIds.Add(id);
            await Exec(db, tx, "INSERT INTO public.lecturers (\"TenantId\",\"Id\",\"EmployeeNumber\",\"FullName\",\"Email\") VALUES (@t,@id,@no,@n,@e)",
                ("t", t), ("id", id), ("no", number), ("n", name), ("e", email));
            await Exec(db, tx, """
                INSERT INTO public.app_users ("TenantId","Id","Email","PasswordHash","Role","Active") VALUES (@t,gen_random_uuid(),@e,@h,'Lecturer',true)
                ON CONFLICT ("TenantId","Email") DO UPDATE SET "PasswordHash" = EXCLUDED."PasswordHash", "Role" = 'Lecturer', "Active" = true, "StudentId" = NULL
                """, ("t", t), ("e", email), ("h", PasswordService.Hash(lecturerPassword)));
        }
        var studentIds = new List<Guid>();
        for (var i = 1; i <= 30; i++)
        {
            var id = Guid.NewGuid(); studentIds.Add(id);
            await Exec(db, tx, "INSERT INTO public.students (\"TenantId\",\"Id\",\"StudentNumber\",\"FullName\") VALUES (@t,@id,@no,@n)",
                ("t", t), ("id", id), ("no", $"{plan.StudentPrefix}{i:0000}"), ("n", StudentName(i, plan.Seed % 97)));
            await Exec(db, tx, """
                INSERT INTO public.app_users ("TenantId","Id","Email","PasswordHash","Role","Active","StudentId") VALUES (@t,gen_random_uuid(),@e,@h,'Student',true,@s)
                ON CONFLICT ("TenantId","Email") DO UPDATE SET "PasswordHash" = EXCLUDED."PasswordHash", "Role" = 'Student', "Active" = true, "StudentId" = EXCLUDED."StudentId"
                """, ("t", t), ("e", $"sv{i:00}@{plan.Slug}.edu.vn"), ("h", PasswordService.Hash(studentPassword)), ("s", id));
        }
        // Two class sections: course 1 (all 30 students) and course 2 (first 20 students).
        var classIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        for (var c = 0; c < 2; c++)
        {
            await Exec(db, tx, "INSERT INTO public.class_sections (tenant_id,id,course_id,semester_id,lecturer_id,code,name) VALUES (@t,@id,@co,@se,@le,@code,@name)",
                ("t", t), ("id", classIds[c]), ("co", courseIds[c]), ("se", semesterId), ("le", lecturerIds[c]),
                ("code", $"{plan.Courses[c].Code} 1"), ("name", $"{plan.Courses[c].Title} – Nhóm 1"));
            foreach (var s in studentIds.Take(c == 0 ? 30 : 20))
                await Exec(db, tx, "INSERT INTO public.enrollments (tenant_id,class_id,student_id) VALUES (@t,@c,@s)", ("t", t), ("c", classIds[c]), ("s", s));
        }
        await Exec(db, tx, "INSERT INTO public.grading_formulas (\"TenantId\",\"Version\",\"AttendanceWeight\",\"MidtermWeight\",\"FinalWeight\",\"Expression\",\"Published\") VALUES (@t,1,@a,@m,@f,@x,true)",
            ("t", t), ("a", plan.Weights[0]), ("m", plan.Weights[1]), ("f", plan.Weights[2]), ("x", plan.Expression));

        // Open exam (class 1): 10 multiple-choice questions, attempts for every enrolled student.
        var openExam = Guid.NewGuid();
        await Exec(db, tx, "INSERT INTO public.exams (\"TenantId\",\"Id\",\"Title\",\"OpensAt\",\"ClosesAt\",\"ClassId\",\"DurationMinutes\",\"Published\") VALUES (@t,@id,@title,@o,@c,@cl,45,true)",
            ("t", t), ("id", openExam), ("title", $"Kiểm tra giữa kỳ – {plan.Courses[0].Title}"), ("o", now.AddMinutes(-10)), ("c", now.AddDays(7)), ("cl", classIds[0]));
        await InsertQuestions(db, tx, t, openExam, plan.OpenExam);
        foreach (var s in studentIds)
            await Exec(db, tx, "INSERT INTO public.exam_attempts (\"TenantId\",\"Id\",\"ExamId\",\"StudentId\",\"Status\") VALUES (@t,gen_random_uuid(),@e,@s,'Open')", ("t", t), ("e", openExam), ("s", s));

        // Closed exam (class 2) with auto-graded scores: 18 of 20 students submitted, 2 did not.
        var closedExam = Guid.NewGuid();
        await Exec(db, tx, "INSERT INTO public.exams (\"TenantId\",\"Id\",\"Title\",\"OpensAt\",\"ClosesAt\",\"ClassId\",\"DurationMinutes\",\"Published\") VALUES (@t,@id,@title,@o,@c,@cl,15,true)",
            ("t", t), ("id", closedExam), ("title", $"Kiểm tra 15 phút – {plan.Courses[1].Title}"), ("o", now.AddDays(-10)), ("c", now.AddDays(-10).AddMinutes(30)), ("cl", classIds[1]));
        var closedQuestions = await InsertQuestions(db, tx, t, closedExam, plan.ClosedExam);
        var closedScores = new Dictionary<Guid, decimal>();
        for (var i = 0; i < 20; i++)
        {
            var studentId = studentIds[i];
            var attemptId = Guid.NewGuid();
            var submitted = i < 18;
            await Exec(db, tx, "INSERT INTO public.exam_attempts (\"TenantId\",\"Id\",\"ExamId\",\"StudentId\",\"Status\") VALUES (@t,@id,@e,@s,@st)",
                ("t", t), ("id", attemptId), ("e", closedExam), ("s", studentId), ("st", submitted ? "Submitted" : "Open"));
            if (!submitted) continue;
            var skill = i % 9 == 4 ? 0.25 : 0.55 + random.NextDouble() * 0.45;
            var answers = new Dictionary<string, string>();
            decimal score = 0;
            foreach (var (qid, q) in closedQuestions)
            {
                var correct = random.NextDouble() < skill;
                answers[qid.ToString()] = correct ? q.Correct : (q.Correct == "A" ? "B" : "A");
                if (correct) score += 1;
            }
            var submissionId = Guid.NewGuid();
            var receiptId = Guid.NewGuid();
            var at = now.AddDays(-10).AddMinutes(5 + i % 10);
            await Exec(db, tx, "INSERT INTO public.exam_submissions (\"TenantId\",\"Id\",\"AttemptId\",\"StudentId\",\"IdempotencyKey\",\"AnswersJson\",\"Status\",\"ReceivedAt\",\"Score\",\"MaxScore\") VALUES (@t,@id,@a,@s,gen_random_uuid(),@j,'Processed',@at,@sc,@max)",
                ("t", t), ("id", submissionId), ("a", attemptId), ("s", studentId), ("j", new Json(JsonSerializer.Serialize(answers))), ("at", at), ("sc", score), ("max", (decimal)closedQuestions.Count));
            await Exec(db, tx, "INSERT INTO public.submission_receipts (\"TenantId\",\"Id\",\"SubmissionId\",\"Status\",\"ReceivedAt\") VALUES (@t,@id,@s,'Processed',@at)", ("t", t), ("id", receiptId), ("s", submissionId), ("at", at));
            await Exec(db, tx, "INSERT INTO public.submission_outbox (\"TenantId\",\"Id\",\"ReceiptId\",\"PublishedAt\",\"CreatedAt\") VALUES (@t,gen_random_uuid(),@r,@at,@at)", ("t", t), ("r", receiptId), ("at", at));
            closedScores[studentId] = Math.Round(score / closedQuestions.Count * 10m, 1);
        }

        // Gradebook components (0–10). Class 1 has no final yet (projected); class 2 uses the closed exam as final.
        for (var c = 0; c < 2; c++)
            foreach (var (s, i) in studentIds.Take(c == 0 ? 30 : 20).Select((s, i) => (s, i)))
            {
                var weak = i % 9 == 4;
                decimal Score(double lo, double hi) => Math.Round((decimal)(lo + random.NextDouble() * (hi - lo)), 1);
                var attendance = weak ? Score(3, 5) : Score(7, 10);
                var midterm = weak ? Score(1.5, 3.5) : Score(5, 9.5);
                decimal? final = c == 1 ? closedScores.GetValueOrDefault(s, 0m) : null;
                await Exec(db, tx, "INSERT INTO public.class_grades (tenant_id,class_id,student_id,attendance,midterm,final) VALUES (@t,@c,@s,@a,@m,@f)",
                    ("t", t), ("c", classIds[c]), ("s", s), ("a", attendance), ("m", midterm), ("f", (object?)final ?? DBNull.Value));
            }
        await SeedExtensions(db, tx, plan, t, classIds, studentIds, lecturerIds, now, random);
        return $"semester=1 courses={courseIds.Count} lecturers={lecturerIds.Count} classes=2 students={studentIds.Count} openExamQuestions={plan.OpenExam.Length} closedExamSubmissions={closedScores.Count} formula=v1(\"{plan.Expression}\")";
    }

    // Feature tables added after 012 (materials, assignments, attendance, risk rules).
    private static async Task SeedExtensions(NpgsqlConnection db, NpgsqlTransaction tx, TenantPlan plan, Guid t, Guid[] classIds, List<Guid> studentIds, List<Guid> lecturerIds, DateTimeOffset now, Random random)
    {
        var creator = await Scalar(db, tx, "SELECT \"Id\" FROM public.app_users WHERE \"Role\" = 'Lecturer' ORDER BY \"Email\" LIMIT 1");
        var actor = creator is Guid g ? g : Guid.Empty;
        // Materials: links/videos (uploads are exercised by the tests and the UI).
        foreach (var (c, title, kind, url) in new[]
        {
            (0, $"Đề cương học phần {plan.Courses[0].Code}", "pdf", $"https://lms.{plan.Slug}.edu.vn/files/{plan.Courses[0].Code}-de-cuong.pdf"),
            (0, "Video bài giảng tuần 1", "video", $"https://video.{plan.Slug}.edu.vn/{plan.Courses[0].Code}/tuan-01"),
            (0, "Tài liệu tham khảo", "link", $"https://thuvien.{plan.Slug}.edu.vn/{plan.Courses[0].Code}"),
            (1, $"Slide chương 1 – {plan.Courses[1].Title}", "pdf", $"https://lms.{plan.Slug}.edu.vn/files/{plan.Courses[1].Code}-chuong-1.pdf"),
        })
            await Exec(db, tx, "INSERT INTO public.class_materials (tenant_id,id,class_id,title,kind,url,created_by) VALUES (@t,gen_random_uuid(),@c,@ti,@k,@u,@by)",
                ("t", t), ("c", classIds[c]), ("ti", title), ("k", kind), ("u", url), ("by", actor));
        // Assignments in class 1: two past due, one open. Weak students skip work (feeds the at-risk rules).
        var assignments = new[] { ("Bài tập 1", -14), ("Bài tập 2", -3), ("Bài tập 3 (đồ án nhỏ)", 7) };
        for (var a = 0; a < assignments.Length; a++)
        {
            var id = Guid.NewGuid();
            await Exec(db, tx, "INSERT INTO public.assignments (tenant_id,id,class_id,title,description,due_at,created_by) VALUES (@t,@id,@c,@ti,@d,@due,@by)",
                ("t", t), ("id", id), ("c", classIds[0]), ("ti", $"{assignments[a].Item1} – {plan.Courses[0].Title}"),
                ("d", "Nộp bài làm dạng văn bản; hệ thống tự kiểm tra đạo văn."), ("due", now.AddDays(assignments[a].Item2)), ("by", actor));
            if (assignments[a].Item2 > 0) continue;
            for (var i = 0; i < studentIds.Count; i++)
            {
                if (i % 9 == 4 || (a == 0 && i % 7 == 6) || (a == 1 && (i % 5 == 3 || i % 7 == 6))) continue;
                await Exec(db, tx, "INSERT INTO public.assignment_submissions (tenant_id,id,assignment_id,student_id,content,submitted_at,plagiarism_status,similarity,plagiarism_attempts,checked_at) VALUES (@t,gen_random_uuid(),@a,@s,@body,@at,'Done',@sim,1,@at)",
                    ("t", t), ("a", id), ("s", studentIds[i]), ("body", $"Bài làm của sinh viên {i + 1}: trình bày lời giải và ví dụ minh họa."),
                    ("at", now.AddDays(assignments[a].Item2 - 1)), ("sim", Math.Round((decimal)(3 + random.NextDouble() * 37), 1)));
            }
        }
        // Six past attendance sessions in class 1 (normally created by the QR attendance plugin).
        for (var w = 6; w >= 1; w--)
        {
            var sid = Guid.NewGuid();
            var opened = now.AddDays(-7 * w);
            await Exec(db, tx, "INSERT INTO public.attendance_sessions (tenant_id,id,class_id,opened_by,opened_at,expires_at) VALUES (@t,@id,@c,@by,@o,@e)",
                ("t", t), ("id", sid), ("c", classIds[0]), ("by", actor), ("o", opened), ("e", opened.AddSeconds(60)));
            for (var i = 0; i < studentIds.Count; i++)
                if (random.NextDouble() < (i % 9 == 4 ? 0.5 : i % 11 == 7 ? 0.6 : 0.97))
                    await Exec(db, tx, "INSERT INTO public.attendance_records (tenant_id,session_id,student_id,checked_at) VALUES (@t,@s,@st,@at)",
                        ("t", t), ("s", sid), ("st", studentIds[i]), ("at", opened.AddSeconds(20)));
        }
        await Exec(db, tx, "INSERT INTO public.risk_rules (tenant_id) VALUES (@t)", ("t", t));
        // Demo state for the microkernel story: school A has the QR attendance plugin enabled, school B does not.
        if (plan.Slug == "a")
            await Exec(db, tx, "INSERT INTO public.tenant_plugins (\"TenantId\",\"PluginId\",\"State\") SELECT @t,'attendance-qr','Enabled' WHERE EXISTS (SELECT 1 FROM public.plugin_catalog WHERE \"Id\"='attendance-qr' AND \"Approved\")", ("t", t));
    }

    private static async Task<object?> Scalar(NpgsqlConnection db, NpgsqlTransaction tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, db, tx);
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task<List<(Guid Id, Q Question)>> InsertQuestions(NpgsqlConnection db, NpgsqlTransaction tx, Guid t, Guid examId, Q[] questions)
    {
        var list = new List<(Guid, Q)>();
        foreach (var q in questions)
        {
            var id = Guid.NewGuid();
            var options = JsonSerializer.Serialize(q.Options.Select((text, i) => new { key = ((char)('A' + i)).ToString(), text }));
            await Exec(db, tx, "INSERT INTO public.questions (\"TenantId\",\"Id\",\"ExamId\",\"Prompt\",\"Options\",\"CorrectAnswer\",\"Multiple\",\"Points\") VALUES (@t,@id,@e,@p,@o,@c,@m,1)",
                ("t", t), ("id", id), ("e", examId), ("p", q.Prompt), ("o", new Json(options)), ("c", q.Correct), ("m", q.Correct.Contains(',')));
            list.Add((id, q));
        }
        return list;
    }

    internal sealed record Json(string Value);

    internal static async Task<int> Exec(NpgsqlConnection db, NpgsqlTransaction? tx, string sql, params (string Name, object Value)[] values)
    {
        await using var cmd = new NpgsqlCommand(sql, db, tx);
        foreach (var (name, value) in values)
        {
            if (value is Json json) cmd.Parameters.AddWithValue(name, NpgsqlDbType.Jsonb, json.Value);
            else cmd.Parameters.AddWithValue(name, value);
        }
        return await cmd.ExecuteNonQueryAsync();
    }
}
