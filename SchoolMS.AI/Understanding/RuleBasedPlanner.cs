using System.Text.RegularExpressions;
using SchoolMS.AI.Query;
using SchoolMS.AI.Semantic;
using V = SchoolMS.AI.Understanding.Vocabulary;

namespace SchoolMS.AI.Understanding;

public sealed record PlannedQuery(string Title, QuerySpec Spec);

public sealed class Plan
{
    public List<PlannedQuery> Queries { get; } = new();
    /// <summary>A direct answer that needs no data (greeting, "that class does not exist" ...).</summary>
    public string? Reply { get; set; }
    public List<string> Warnings { get; } = new();
    /// <summary>Words that were not understood and therefore did NOT narrow the result.</summary>
    public List<string> Unknown { get; } = new();
    /// <summary>True when every word was understood, so no AI model is needed.</summary>
    public bool Confident => Reply != null || (Queries.Count > 0 && Unknown.Count == 0 && Warnings.Count == 0);
    public bool Understood => Reply != null || Queries.Count > 0;
}

/// <summary>
/// The free, offline "brain": turns an English / Hinglish question into report requests using fixed rules and the names
/// found in the database. It never guesses silently - what it could not use is returned in Unknown / Warnings.
/// </summary>
public sealed class RuleBasedPlanner(Lookups lookups, DateTime today)
{
    // ── what was found in the question ─────────────────────────────────────
    sealed class Entity
    {
        public required string Label;
        public required List<(string Field, List<string> Values)> Candidates;
        public bool Negated;
        /// <summary>The same word also names a topic ("salary"), so no warning when it cannot be used as a filter.</summary>
        public bool Soft;
    }

    sealed record Condition(string Op, decimal Value, decimal? Upper, bool Percent);

    sealed class Found
    {
        public List<DateRange> Dates = new();
        public List<string> Groups = new();
        public List<Entity> Entities = new();
        public List<(int Id, string Name)> Students = new();
        public List<(int Id, string Name)> Faculty = new();
        public HashSet<string> Flags = new();
        public List<Condition> Conditions = new();
        public string? Chart;
        public int? Top;
        public int Direction;            // +1 highest, -1 lowest
        public bool Latest;
        public bool HasModifiers => Dates.Count > 0 || Groups.Count > 0 || Entities.Count > 0 || Students.Count > 0 || Faculty.Count > 0
                                    || Flags.Count > 0 || Conditions.Count > 0 || Chart != null || Top != null || Direction != 0 || Latest;
    }

    public Plan Create(string question, QuerySpec? previous)
    {
        var plan = new Plan();
        var q = new QuestionText(question);

        if (q.Full.Length == 0) { plan.Reply = HelpText; return plan; }
        if (Regex.IsMatch(q.Full, @"^(hi+|hello|hey|hlo|namaste|namaskar|good\s+(morning|afternoon|evening)|salam)( (ji|sir|there))?$"))
        {
            plan.Reply = "Namaste! 👋 Fees, pending, attendance, marks, students, kharcha, salary — kuch bhi puchiye. Date ya class ke saath bhi puch sakte hain.";
            return plan;
        }
        if (Regex.IsMatch(q.Full, @"^(thanks?|thank\s+you|thanku|shukriya|dhanyavad|ok|okay|theek|thik|great|nice|good)( (ji|sir|hai))?$"))
        {
            plan.Reply = "Aapka swagat hai! Aur kuch chahiye to puchiye.";
            return plan;
        }
        if (q.Has(@"help|madad") && q.Full.Split(' ').Length <= 4 || q.Has(@"kya\s+kya\s+(puch|pooch|kar|bata)\w*|what\s+can\s+you|kaise\s+use"))
        {
            plan.Reply = HelpText;
            return plan;
        }
        if (Regex.IsMatch(q.Full, @"^(delete|remove|update|insert|edit|change|drop|truncate|add)\b") ||
            q.Has(@"(delete|remove|hata|hatao|mita|mitao|badal|update|edit|change|insert|enter|save)\s*(kar\s*do|karo|kardo|kar\s+dijiye|do|de\s*do)"))
        {
            plan.Reply = "Main sirf data **dikha** sakta hoon — kuch bhi add, edit ya delete nahi kar sakta (read-only). Badlav ke liye website ka sambandhit page use karein.";
            return plan;
        }

        var f = new Found();
        var preferFuture = q.Has(@"birthdays?|janmdin|janamdin|bday|lectures?|timetable|time\s*table|schedule|next\s+follow\s*-?\s*ups?|tasks?");

        AdmissionOrReceipt(q, f);
        if (!AcademicYears(q, f, plan)) return plan;
        var dates = DateRangeParser.Parse(q, today, preferFuture);
        if (dates.Problems.Count > 0) { plan.Reply = string.Join(" ", dates.Problems) + " Date dobara likhein (jaise 01-11-2026 se 15-11-2026)."; return plan; }
        f.Dates = dates.Ranges;

        // what the user wants to see
        if (q.Take(@"pie|donut|doughnut")) f.Chart = "pie";
        if (q.Take(@"line\s+(?:chart|graph)|trend")) f.Chart ??= "line";
        if (q.Take(@"bar|column")) f.Chart ??= "bar";
        if (q.TakeAll(@"chart|charts|graph|graphs|graphical|visual|visually").Count > 0) f.Chart ??= "auto";
        var reportWord = q.Has(@"report|reports");
        var compareWord = q.TakeAll(@"vs|versus|compare|compared|comparison|tulna|muqabla|mukabla|banam").Count > 0;

        Groups(q, f);
        TopAndSort(q, f);
        Conditions(q, f);
        Flags(q, f);
        NamedValues(q, f);
        if (!Classes(q, f, plan)) return plan;
        People(q, f);

        var score = Score(q, f);

        // everything that is a topic word is now understood
        foreach (var (_, pattern, _) in V.Intents) q.TakeAll(pattern);
        q.TakeAll($"{V.FeeWords}|{V.PendingWords}|{V.CollectionWords}|{V.AttendanceWords}|{V.TeacherWords}");
        q.TakeAll(@"percentage|percent|pratishat|discount|dashboard|overview|profile|summary|daily|history");
        plan.Unknown.AddRange(q.Leftover().Where(w => !V.Filler.Contains(w) && (w.Length > 1 || char.IsDigit(w[0]))).Distinct());

        var best = score.Count == 0 ? (Key: "", Value: 0) : score.OrderByDescending(s => s.Value).Select(s => (s.Key, s.Value)).First();

        // ── follow-up on the previous answer ───────────────────────────
        var marker = Regex.IsMatch(q.Full, @"^(aur|ab|and|now|also|sirf|only|same|phir|fir|bas)\b") ||
                     q.Has(@"isko|isme|iska|iski|iske|inko|inme|inka|usko|usme|uska|uski|yahi|isi|wahi");
        if (previous != null && SchoolCatalog.Find(previous.Dataset) != null && f.HasModifiers &&
            (best.Value == 0 || (marker && (best.Key == previous.Dataset || (best.Key == "students" && best.Value <= 2)))))
        {
            var spec = Build(previous.Dataset, q, f, plan, previous.Clone(), compareWord, reportWord);
            plan.Queries.Add(new PlannedQuery(SchoolCatalog.Find(spec.Dataset)!.Title, spec));
            return plan;
        }

        // ── whole day / whole student overviews ────────────────────────
        var overviewAsked = q.Has(@"overview|dashboard|(?:aaj|today|daily|full|complete|overall|pura|poora|puri|poori)\s+(?:ka\s+|ki\s+)?(?:report|summary|hisab|hisaab|status)|summary");
        if (f.Students.Count > 0 && (best.Value == 0 || best.Key == "students"))
        {
            StudentProfile(q, f, plan);
            return plan;
        }
        if (overviewAsked && best.Value <= 2 && f.Students.Count == 0)
        {
            Overview(f, plan);
            return plan;
        }

        if (best.Value == 0)
        {
            // new dataset not named, but the earlier one plus "aur ..." was handled above
            return plan;
        }

        var key = best.Key;
        // a ranking has no dates or single exams: answer those from the marks themselves
        if (key == "rankings" && (f.Dates.Count > 0 || f.Entities.Any(e => e.Candidates.Any(c => c.Field == "exam"))))
        {
            key = "marks";
            if (!f.Groups.Contains("student")) f.Groups.Insert(0, "student");
            if (f.Direction == 0) f.Direction = 1;
        }

        var fresh = new QuerySpec { Dataset = key };
        // "aur 10th ka pending" keeps the class / batch / student of the previous question
        if (previous != null && marker && f.Entities.Count == 0 && f.Students.Count == 0)
        {
            var target = SchoolCatalog.Find(key)!;
            fresh.Filters.AddRange(previous.Clone().Filters.Where(x => x.Field is "class" or "batch" or "medium" or "student_id" && target.Field(x.Field) != null));
        }
        var built = Build(key, q, f, plan, fresh, compareWord, reportWord);
        plan.Queries.Add(new PlannedQuery(SchoolCatalog.Find(key)!.Title, built));
        return plan;
    }

    public const string HelpText =
        "Main aapke database se seedha jawab deta hoon. Aise puch sakte hain:\n" +
        "• Is mahine ki fee collection class wise chart me\n" +
        "• 1 october se 15 november tak cash collection\n" +
        "• 10th ke pending fees wale students\n" +
        "• 5000 se jyada pending kiski hai\n" +
        "• Aaj kaun kaun absent hai / 75% se kam attendance wale\n" +
        "• Top 5 students 9th class\n" +
        "• Pichle 3 mahine ka income vs expense\n" +
        "• Student ka naam likhein — uski poori profile\n" +
        "Phir follow-up bhi: \"isko batch wise dikhao\", \"pie chart me\", \"sirf 9th\".";

    // ══ extraction ══════════════════════════════════════════════════════════
    bool AcademicYears(QuestionText q, Found f, Plan plan)
    {
        var values = new List<string>();
        foreach (var m in Regex.Matches(q.Rest, QuestionText.Bounded(@"(20\d\d)\s*[-/]\s*(20\d\d|\d\d)(?![-/.]\d)")).ToList())
        {
            var a = int.Parse(m.Groups[1].Value);
            var b = int.Parse(m.Groups[2].Value);
            if (b < 100) b += a / 100 * 100;
            if (b != a + 1) continue;
            var name = lookups.Years.FirstOrDefault(y => y.StartsWith(a.ToString(), StringComparison.Ordinal));
            if (name == null)
            {
                plan.Reply = $"Academic year {a}-{b} database me nahi hai. Maujood: {string.Join(", ", lookups.Years)}.";
                return false;
            }
            values.Add(name);
            q.Mark(m.Index, m.Length);
            q.Take(@"academic\s*year|session|saal|year");
        }
        if (values.Count == 0 && q.Take(@"(?:last|previous|pichle|pichla|pichhle)\s+(?:academic\s*year|session)"))
        {
            var start = (today.Month >= 4 ? today.Year : today.Year - 1) - 1;
            var name = lookups.Years.FirstOrDefault(y => y.StartsWith(start.ToString(), StringComparison.Ordinal));
            if (name == null) { plan.Reply = $"Pichla academic year ({start}-{start + 1}) database me nahi hai."; return false; }
            values.Add(name);
        }
        q.Take(@"(?:this|current|is|iss|chalu)\s+(?:academic\s*year|session)");
        if (values.Count > 0)
            f.Entities.Add(new Entity { Label = string.Join(", ", values), Candidates = new() { ("academic_year", values) } });
        return true;
    }

    static void Groups(QuestionText q, Found f)
    {
        const string Wise = @"(?:wise|wize|vise|waise|wice|vice)";
        var any = string.Join("|", V.Dimensions.Select(d => $"(?<{d.Key}>{d.Pattern})"));
        var plain = string.Join("|", V.Dimensions.Select(d => d.Pattern));
        void Add(Match m)
        {
            var key = V.Dimensions.First(d => m.Groups[d.Key].Success).Key;
            if (!f.Groups.Contains(key)) f.Groups.Add(key);
        }

        // "class aur month wise"
        while (true)
        {
            var m = Regex.Match(q.Rest, QuestionText.Bounded($@"(?:{any})\s*(?:aur|and|&|,)\s*(?=(?:{plain})\s*-?\s*{Wise})"));
            if (!m.Success) break;
            Add(m); q.Mark(m.Index, m.Length);
        }
        foreach (var pattern in new[]
        {
            $@"(?:{any})\s*-?\s*{Wise}",
            $@"(?:har|per|each|every|group\s+by|grouped\s+by|by)\s+(?:{any})",
            $@"(?:{any})\s+(?:ke\s+)?(?:hisab|hisaab|anusar)(?:\s+se)?",
        })
            foreach (var m in q.TakeAll(pattern)) Add(m);

        // "kis class me sabse jyada", "which month has the lowest"
        if (q.Has(@"sabse|highest|lowest|maximum|minimum|most|least|max|min"))
            foreach (var m in q.TakeAll($@"(?:kis|kaun\s*s[aie]|kon\s*s[aie]|which|konsi|konsa)\s+(?:{any})")) Add(m);

        foreach (var (word, key) in new[] { ("monthly|mahinewar", "month"), ("daily|datewise|dinwise|rozana", "day"), ("weekly", "week"), ("yearly|annual|saalana", "year") })
            if (!(key == "week" && q.Has(@"weekly\s+test")) && q.Take(word) && !f.Groups.Contains(key)) f.Groups.Add(key);
    }

    static void TopAndSort(QuestionText q, Found f)
    {
        const string High = @"top|highest|first|best";
        const string Low = @"bottom|lowest|worst|least";
        const string Late = @"latest|recent|last|aakhri|akhri|aakhiri";
        if (q.Take($@"(?<w>{High}|{Low}|{Late})\s+(?<n>\d{{1,3}})", out var m) || q.Take($@"(?<n>\d{{1,3}})\s+(?<w>{High}|{Low}|latest|recent|aakhri|akhri)", out m))
        {
            f.Top = int.Parse(m.Groups["n"].Value);
            var w = m.Groups["w"].Value;
            if (Regex.IsMatch(w, $"^({Late})$")) f.Latest = true;
            else f.Direction = Regex.IsMatch(w, $"^({Low})$") ? -1 : 1;
        }
        if (q.Take(@"sabse\s+(?:jyada|zyada|jada|adhik|bada|badi|bade|acha|achha|acche|achhe|upar|tez)|highest|maximum|max|most|top|best")) f.Direction = 1;
        if (q.Take(@"sabse\s+(?:kam|chhota|chhoti|chota|kharab|kamzor|kamjor|neeche|niche)|lowest|minimum|min|least|worst|bottom|weak|kamzor")) f.Direction = -1;
        if (q.Take(@"latest|recent|aakhri|akhri|aakhiri")) f.Latest = true;
        q.Take(@"sabse");
        // "sabse jyada pending wale 5 students"
        if (f.Top == null && (f.Direction != 0 || f.Latest) && q.Take(@"(?<n>\d{1,3})(?=\s*(?:students?|bachche|bacche|log|naam|records?|receipts?|payments?|entries|teachers?|kharche?)(?![\p{L}]))", out var count))
            f.Top = int.Parse(count.Groups["n"].Value);
    }

    static void Conditions(QuestionText q, Found f)
    {
        const string Unit = @"k|hazar|hajar|hazaar|thousand|lakh|lac|%|percent|pratishat|rupaye|rupees|rupay|rs|₹";
        static string Num(string n) => $@"(?:₹\s*|rs\s+)?(?<{n}>\d+(?:\.\d+)?)\s*(?<{n}u>(?:{Unit})(?![\p{{L}}]))?";
        const string More = @"jyada|zyada|jada|adhik|upar|above|bada|badi|bade|more|greater";
        const string Less = @"kam|neeche|niche|below|chhota|chota|less";

        static (decimal V, bool Pct) Read(Match m, string n)
        {
            var v = decimal.Parse(m.Groups[n].Value, Fmt.Inv);
            var u = m.Groups[n + "u"].Value;
            if (u is "k" or "hazar" or "hajar" or "hazaar" or "thousand") v *= 1000;
            if (u is "lakh" or "lac") v *= 100000;
            return (v, u is "%" or "percent" or "pratishat");
        }

        while (q.Take($@"(?:between\s+)?{Num("a")}\s+(?:and|aur|se|to|-)\s+{Num("b")}\s+(?:ke\s+)?(?:beech|bich|between|tak)(?:\s+(?:me|mein))?", out var m)
               || q.Take($@"between\s+{Num("a")}\s+(?:and|aur|to|-)\s+{Num("b")}", out m))
        {
            var (a, pa) = Read(m, "a");
            var (b, pb) = Read(m, "b");
            f.Conditions.Add(new Condition("between", Math.Min(a, b), Math.Max(a, b), pa || pb));
        }
        foreach (var (op, pattern) in new[]
        {
            ("gt", $@"{Num("a")}\s*(?:se\s+)?(?:{More})(?:\s+(?:than|ka|ki|ke))?|{Num("a")}\s*\+"),
            ("gt", $@"(?:above|over|more\s+than|greater\s+than|>=?)\s*{Num("a")}|(?:{More})\s+than\s+{Num("a")}"),
            ("lt", $@"{Num("a")}\s*(?:se\s+)?(?:{Less})(?:\s+(?:than|ka|ki|ke))?"),
            ("lt", $@"(?:below|under|less\s+than|<=?)\s*{Num("a")}"),
        })
            while (q.Take(pattern, out var m))
            {
                var (v, pct) = Read(m, "a");
                f.Conditions.Add(new Condition(op, v, null, pct));
            }
    }

    static void Flags(QuestionText q, Found f)
    {
        void Flag(string name, string pattern) { if (q.TakeAll(pattern).Count > 0) f.Flags.Add(name); }
        const string No = @"(?:nahi|nahin|nhi|ni|not|na)";
        Flag("never_paid", $@"(?:bilkul|ek\s+bhi|kuch\s+bhi)\s+(?:fees?\s+)?{No}(?:\s+(?:bhari|bhara|bhare|di|diya|diye|jama|paid|ki|kiya|kari))?|never\s+paid");
        const string Full = @"(?:puri|poori|pura|poora|full)";
        const string Gave = @"(?:bhar|jama|de\s|di|diya|paid|kar|chuka|chuke)\w*(?:\s+(?:di|diya|diye|hai|he|chuke|chuka))*";
        Flag("cleared", $@"(?:{V.PendingWords})\s+{No}(?:\s+(?:hai|he))?|no\s+(?:pending|dues?|balance)|fully\s+paid|zero\s+balance|{Full}\s+(?:fees?\s+)?{Gave}|fees?\s+{Full}\s+{Gave}");
        Flag("not_paid", $@"{No}\s+(?:paid|bhari|bhara|bhare|di|diya|diye|jama|pay|bharne\s+wale)(?:\s+(?:ki|kiya|kari|kar\w*|hai|he))?|(?:fees?\s+)?{No}\s+(?:aayi|aaya|aaye|mili|mila)|haven\s*t\s+paid|unpaid\s+in|did\s+not\s+pay|without\s+payment");
        Flag("absent", @"absent|absents|absentee|absentees|anupasthit|gairhazir|gair\s+hazir|nahi\s+aaye|nahi\s+aaya|nahi\s+aayi");
        Flag("present", @"present|upasthit|hazir\s+the");
        Flag("late", @"late\s+(?:aaye|aane\s+wale|students?|comers?)|late(?!\s+fine)");
        Flag("unpaid", @"unpaid");
        Flag("partial", @"partial|partially|adhi\s+fees?|thodi\s+fees?");
        Flag("paid", @"paid");
        Flag("fee_not_set", @"fees?\s+not\s+set|fees?\s+set\s+nahi");
        Flag("completed", @"completed|complete\s+ho\w*|done|poore\s+ho\w*");
        Flag("cancelled", @"cancelled|canceled|cancel|radd");
        Flag("scheduled", @"scheduled|upcoming");
        Flag("failed", @"fail|failed|fail\s+hone\s+wale");
        Flag("passed", @"pass|passed|pass\s+hone\s+wale");
        Flag("success", @"successful|success");
        Flag("female", @"female|females|girl|girls|ladki|ladkiya|ladkiyan|ladkiyon");
        Flag("male", @"male|males|boy|boys|ladke|ladka|ladkon");
        Flag("with_inactive", @"(?:including|include|with)\s+inactive|inactive\s+bhi|active\s+(?:and\s+|aur\s+)?inactive");
        Flag("inactive", @"inactive|deactivated|band\s+students?");
        Flag("without_salary", @"salary\s+(?:ke\s+bina|chhod\s*(?:kar|ke)?|ke\s+alawa)|(?:without|excluding|except|bina)\s+(?:teacher\s+)?salary");
        Flag("next_followup", @"(?:next|due|agle|agla|pending)\s+follow\s*-?\s*ups?|follow\s*-?\s*ups?\s+(?:due|karne\s+h\w+|baki)");
    }

    static void AdmissionOrReceipt(QuestionText q, Found f)
    {
        foreach (var m in q.TakeAll(@"(?!(?:fy|ay|to|se)\b)[a-z]{2,6}\s*-\s*(?:20\d\d\s*-\s*)?\d{2,8}"))
        {
            var code = m.Value.Replace(" ", "").ToUpperInvariant();
            var receiptFirst = q.Has(@"receipt|receipts|rasid|raseed");
            f.Entities.Add(new Entity
            {
                Label = code,
                Candidates = receiptFirst
                    ? new() { ("receipt_no", new() { code }), ("admission_no", new() { code }) }
                    : new() { ("admission_no", new() { code }), ("receipt_no", new() { code }), ("expense_no", new() { code }) },
            });
        }
        q.Take(@"admission\s*(?:no|number)|receipt\s*(?:no|number)");
    }

    static string Phrase(string value)
    {
        var words = new QuestionText(value).Full.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "(?!)" : string.Join(@"\s*", words.Select(Regex.Escape));
    }

    void NamedValues(QuestionText q, Found f)
    {
        // value -> every column it could be ("English" is a medium and a subject)
        var all = new Dictionary<string, List<(string Field, string Value)>>(StringComparer.OrdinalIgnoreCase);
        void Add(string field, IEnumerable<string> values)
        {
            foreach (var v in values)
            {
                var key = new QuestionText(v).Full;
                if (key.Length < 2 || V.Filler.Contains(key) || Regex.IsMatch(key, @"^\d+$")) continue;
                if (!all.TryGetValue(key, out var list)) all[key] = list = new();
                list.Add((field, v));
            }
        }
        Add("fee_type", lookups.FeeTypes);
        Add("category", lookups.ExpenseCategories);
        Add("exam", lookups.Exams);
        Add("subject", lookups.Subjects);
        Add("medium", lookups.Mediums);
        Add("batch", lookups.Batches);
        Add("class", lookups.Classes.Where(c => !c.Any(char.IsDigit)));

        // "english medium" can only mean the medium
        foreach (var medium in lookups.Mediums)
            if (q.Take($@"{Phrase(medium)}\s+medium"))
                f.Entities.Add(new Entity { Label = medium + " medium", Candidates = new() { ("medium", new() { medium }) } });

        foreach (var (key, targets) in all.OrderByDescending(a => a.Key.Length))
        {
            var pattern = Phrase(key);
            if (!q.Take(pattern, out var m)) continue;
            var entity = new Entity
            {
                Label = targets[0].Value,
                Candidates = targets.GroupBy(t => t.Field).Select(g => (g.Key, g.Select(x => x.Value).Distinct().ToList())).ToList(),
                Soft = V.Intents.Any(i => Regex.IsMatch(key, QuestionText.Bounded(i.Pattern))) || Regex.IsMatch(key, $"^(?:{V.FeeWords})$"),
                Negated = IsNegated(q.Full, m.Index, m.Length),
            };
            f.Entities.Add(entity);
            if (entity.Candidates.Any(c => c.Field == "batch")) q.Take(@"batch|batches");
            if (entity.Candidates.Any(c => c.Field == "subject")) q.Take(@"subject");
        }

        // everyday words for subjects and expense heads
        var aliases = new (string Field, string Word, string Contains)[]
        {
            ("subject", "maths|math|ganit", "math"), ("subject", "sci|vigyan|vigyaan", "science"), ("subject", "sst|social\\s*science|social", "social"),
            ("subject", "eng|angrezi", "english"), ("subject", "accounts|accountancy", "account"),
            ("category", "bijli|light\\s*bill|bijlee", "electric"), ("category", "stationary|stationari", "stationery"),
            ("category", "kiraya|rent", "rent"), ("category", "marammat|repair|repairing", "maintenance"),
        };
        foreach (var (field, word, contains) in aliases)
        {
            var values = (field == "subject" ? lookups.Subjects : lookups.ExpenseCategories).Where(v => v.Contains(contains, StringComparison.OrdinalIgnoreCase)).ToList();
            if (values.Count > 0 && q.Take(word, out var m))
                f.Entities.Add(new Entity { Label = string.Join(" / ", values), Candidates = new() { (field, values) }, Negated = IsNegated(q.Full, m.Index, m.Length) });
        }

        var modes = new (string Word, string Contains)[] { ("cash|nakad", "cash"), ("upi|gpay|google\\s*pay|phonepe|paytm", "upi"), ("cheque|check\\s+se|chq", "cheque"),
            ("card|debit\\s+card|credit\\s+card", "card"), ("online|net\\s*banking|bank\\s+transfer", "online"), ("demand\\s+draft|dd\\s+se", "draft") };
        foreach (var (word, contains) in modes)
        {
            if (!q.Take(word, out var m)) continue;
            var values = lookups.PaymentModes.Where(p => p.Contains(contains, StringComparison.OrdinalIgnoreCase)).ToList();
            if (values.Count == 0) values.Add(contains == "upi" ? "UPI" : char.ToUpperInvariant(contains[0]) + contains[1..]);
            f.Entities.Add(new Entity { Label = string.Join(" / ", values), Candidates = new() { ("payment_mode", values) }, Negated = IsNegated(q.Full, m.Index, m.Length) });
        }
        // payment modes added by the school in Masters
        foreach (var mode in lookups.PaymentModes.OrderByDescending(m => m.Length))
            if (q.Take(Phrase(mode)))
                f.Entities.Add(new Entity { Label = mode, Candidates = new() { ("payment_mode", new() { mode }) } });
        q.TakeAll(@"ke\s+alawa|chhod\s*(?:kar|ke)|ko\s+chhod\w*|ke\s+bina|except|excluding|without|bina|alawa");
    }

    static bool IsNegated(string text, int index, int length)
    {
        var before = text[..index].TrimEnd();
        var after = text[Math.Min(text.Length, index + length)..];
        return Regex.IsMatch(before, @"(except|excluding|without|bina)$") ||
               Regex.IsMatch(after, @"^(\s+(class|batch|medium|subject|category))?\s*(ke\s+alawa|chhod|ko\s+chhod|ke\s+bina)");
    }

    bool Classes(QuestionText q, Found f, Plan plan)
    {
        var numbers = new List<int>();
        var negated = false;
        const string Suffix = @"(?:th|st|nd|rd|vi|wi|vin|vee|va|vee|ve)";
        var words = new (string Pattern, int No)[] { ("fifth|paanchvi|panchvi|panchavi", 5), ("sixth|chhathi|chathi|chhatthi", 6), ("seventh|saatvi|satvi|satavi", 7),
            ("eighth|aathvi|athvi|athavi", 8), ("ninth|nauvi|navvi|navmi", 9), ("tenth|dasvi|dasvee|dasavi", 10), ("eleventh|gyarvi|gyarahvi|gyarvee", 11), ("twelfth|barvi|barahvi|baarvi", 12) };

        const string NotLecture = @"(?!\s*(?:lecture|period|term|time|installment|unit))";
        foreach (var pattern in new[]
        {
            $@"class(?:es)?\s*-?\s*(?<n>\d{{1,2}})\s*{Suffix}?",
            $@"(?<n>\d{{1,2}})\s*{Suffix}{NotLecture}(?:\s*class(?:es)?)?",
            $@"(?<n>\d{{1,2}})\s*class(?:es)?",
        })
            while (q.Take(pattern, out var m))
            {
                var n = int.Parse(m.Groups["n"].Value);
                numbers.Add(n);
                negated |= IsNegated(q.Full, m.Index, m.Length);
                // "class 8 aur 9", "8th se 10th"
                var end = m.Index + m.Length;
                while (end < q.Rest.Length)
                {
                    var next = Regex.Match(q.Rest[end..], $@"^\s*(?<j>aur|and|&|,|se|to|-)\s*(?<n>\d{{1,2}})\s*{Suffix}?(?![\p{{L}}\p{{N}}%])");
                    if (!next.Success) break;
                    var other = int.Parse(next.Groups["n"].Value);
                    if (next.Groups["j"].Value is "se" or "to" or "-" && other > n) numbers.AddRange(Enumerable.Range(n + 1, other - n));
                    else numbers.Add(other);
                    q.Mark(end, next.Length);
                    end += next.Length;
                }
            }
        foreach (var (pattern, no) in words)
            if (q.Take($@"(?:{pattern})(?:\s*class)?")) numbers.Add(no);

        if (numbers.Count == 0) return true;
        var values = new List<string>();
        var missing = new List<int>();
        foreach (var n in numbers.Distinct())
        {
            var match = lookups.Classes.Where(c => int.TryParse(new string(c.Where(char.IsDigit).ToArray()), out var d) && d == n).ToList();
            if (match.Count == 0) missing.Add(n); else values.AddRange(match);
        }
        if (missing.Count > 0)
        {
            plan.Reply = $"Class {string.Join(", ", missing)} database me nahi hai. Maujood classes: {string.Join(", ", lookups.Classes.OrderBy(c => int.TryParse(new string(c.Where(char.IsDigit).ToArray()), out var d) ? d : 999))}.";
            return false;
        }
        f.Entities.Add(new Entity { Label = "Class " + string.Join(", ", values), Candidates = new() { ("class", values) }, Negated = negated });
        q.TakeAll(@"ke\s+alawa|chhod\s*(?:kar|ke)|except|excluding|without|bina|alawa");
        return true;
    }

    void People(QuestionText q, Found f)
    {
        bool Usable(string w) => w.Length >= 3 && !V.Filler.Contains(w) && !V.Intents.Any(i => Regex.IsMatch(w, "^(?:" + i.Pattern + ")$"));
        const string Honorific = @"sir|maam|ma\s*am|madam|miss|teacher";
        var asksFaculty = q.Has($"{Honorific}|faculty|salary|tankha|pagar");

        // "<staff> ne collect kiya", "collected by <staff>": the login that did the work
        if (q.Has(@"ne|by|dwara") && q.Has(@"collect\w*|jama|vasuli|received|receipts?|payments?|entry|marked|mark\s+ki|follow\s*-?\s*ups?|kharcha|expenses?"))
            foreach (var user in lookups.Users)
            {
                var w = new QuestionText(user).Full.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                var own = w.Where(x => Usable(x) && !Regex.IsMatch(x, $"^(?:{Honorific})$")).ToList();
                if (own.Count == 0 || !own.Any(x => q.Peek(Regex.Escape(x)))) continue;
                foreach (var x in w) q.TakeAll(Regex.Escape(x));
                q.TakeAll($"{Honorific}|ne|by|dwara");
                f.Entities.Add(new Entity
                {
                    Label = user,
                    Candidates = new[] { "collected_by", "followed_by", "marked_by", "entered_by", "assigned_to" }.Select(c => (c, new List<string> { user })).ToList(),
                });
            }

        // teachers: full name, or "<name> sir"
        var facultyHits = new List<(int, string)>();
        foreach (var p in lookups.Faculty)
        {
            var w = new QuestionText(p.Name).Full.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (w.Length == 0) continue;
            var hit = w.Length >= 2 && asksFaculty && q.Take(string.Join(@"\s+", w.Select(Regex.Escape)));
            foreach (var part in w.Where(Usable))
            {
                if (hit) break;
                hit = q.Peek($@"{Regex.Escape(part)}\s+(?:{Honorific})") || q.Peek($@"(?:{Honorific})\s+{Regex.Escape(part)}");
                if (hit) { foreach (var x in w) q.Take(Regex.Escape(x)); }
            }
            if (hit) facultyHits.Add((p.Id, p.Name));
        }
        f.Faculty = facultyHits;

        // students: best kind of match wins (full name > first + last > one name)
        var hits = new List<(Person P, int Level, List<string> Words)>();
        var text = q.Rest;
        bool In(string word) => Regex.IsMatch(text, QuestionText.Bounded(Regex.Escape(word)));
        foreach (var p in lookups.Students)
        {
            var w = new QuestionText(p.Name).Full.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            var usable = w.Where(Usable).ToList();
            if (usable.Count == 0) continue;
            var matched = usable.Where(In).ToList();
            if (matched.Count == 0) continue;
            var level = w.Count >= 2 && Regex.IsMatch(text, QuestionText.Bounded(string.Join(@"\s+", w.Select(Regex.Escape)))) ? 3
                : matched.Count >= 2 ? 2
                : 1;
            hits.Add((p, level, matched));
        }
        if (hits.Count == 0) return;
        var top = hits.Max(h => h.Level);
        var chosen = hits.Where(h => h.Level == top).ToList();
        if (chosen.Any(h => h.P.Active)) chosen = chosen.Where(h => h.P.Active).ToList();
        foreach (var word in chosen.SelectMany(h => h.Words).Distinct()) q.TakeAll(Regex.Escape(word));
        f.Students = chosen.Select(h => (h.P.Id, h.P.Display)).Take(200).ToList();
    }

    Dictionary<string, int> Score(QuestionText q, Found f)
    {
        var score = new Dictionary<string, int>();
        void Add(string key, int points) => score[key] = score.GetValueOrDefault(key) + points;
        foreach (var (dataset, pattern, weight) in V.Intents)
            if (q.Has(pattern)) Add(dataset, weight);

        var fee = q.Has(V.FeeWords);
        var otherTopic = q.Has(@"tasks?|salary|salaries|tankha|pagar|follow\s*-?\s*ups?|followups?|lectures?");
        var pending = q.Has(V.PendingWords) || f.Flags.Overlaps(new[] { "not_paid", "never_paid", "cleared", "fee_not_set" });
        var collect = q.Has(V.CollectionWords) && !f.Flags.Contains("not_paid");
        var feeFlag = f.Flags.Overlaps(new[] { "not_paid", "never_paid", "cleared", "fee_not_set", "partial" });

        if (pending && !otherTopic) Add("fee_dues", fee || feeFlag || q.Has(@"defaulters?") ? 14 : 6);
        if (fee && !otherTopic)
        {
            if (!pending && f.Dates.Count > 0) Add("collections", 4);
            else Add("fee_dues", 3);
            if (collect) Add("collections", 3);
        }
        if (q.Has(@"discount") && !otherTopic) Add(f.Dates.Count > 0 ? "collections" : "fee_dues", 3);
        if (f.Entities.Any(e => e.Candidates.Any(c => c.Field == "payment_mode")) && !otherTopic && !q.Has(@"expense|expenses|kharcha|kharch")) Add("collections", 2);
        if (f.Flags.Overlaps(new[] { "paid", "unpaid" }) && !otherTopic && fee) Add(f.Dates.Count > 0 ? "collections" : "fee_dues", 2);

        var attendance = q.Has(V.AttendanceWords);
        var studentWord = q.Has(@"students?|bachche|bacche|bache");
        if (attendance && !studentWord &&
            (q.Has(@"(?:teachers?|faculty|staff|sirs?)\s+(?:ki\s+|ka\s+|ke\s+)?(?:attendance|hazri|hajri)|(?:attendance|hazri|hajri)\s+(?:of\s+)?(?:teachers?|faculty|staff)")
             || (f.Faculty.Count > 0 && f.Students.Count == 0 && f.Entities.All(e => e.Candidates.All(c => c.Field != "class")))))
            Add("teacher_attendance", 25);

        if (q.Has(@"income|collection|earning") && q.Has(@"expense|expenses|kharcha|kharch")) Add("income_expense", 30);
        if (f.Entities.Any(e => e.Candidates.Any(c => c.Field == "category") && !e.Soft) && !fee) Add("expenses", 4);
        if (f.Entities.Any(e => e.Candidates.Any(c => c.Field == "exam"))) Add("marks", 4);
        if (f.Entities.Any(e => e.Candidates.Any(c => c.Field == "subject")) && score.GetValueOrDefault("attendance") == 0 && score.GetValueOrDefault("lectures") == 0) Add("marks", 1);
        if (q.Has(@"percentage|percent") || f.Conditions.Any(c => c.Percent)) { if (!attendance) Add("marks", 1); }
        var bestStudent = q.Has(@"(?:top|best)(?:\s+\d+)?\s+(?:students?|bachche|bacche)|(?:acch?he?|achh?[ae]|hoshiyar|topper)\s+(?:students?|bachche|bacche)");
        if (!attendance && !fee && !pending && !collect && score.GetValueOrDefault("expenses") == 0 &&
            (bestStudent || f.Direction != 0 && q.Has(@"marks|result|score")))
            Add("rankings", 8);
        // "kis class me sabse jyada students"
        if (f.Direction != 0 && f.Groups.Count > 0 && studentWord && score.Keys.All(k => k == "students")) Add("students", 3);

        if (f.Flags.Overlaps(new[] { "failed", "passed" }) && score.GetValueOrDefault("logins") == 0) Add("marks", 3);
        if (f.Flags.Contains("next_followup")) Add("fee_followups", 6);
        if (score.ContainsKey("study_followups")) score.Remove("fee_followups");
        if (score.ContainsKey("teacher_payments") && !fee) { score.Remove("collections"); score.Remove("fee_dues"); }
        if (f.Flags.Overlaps(new[] { "female", "male", "inactive", "with_inactive" })) Add("students", 1);
        if (f.Flags.Contains("without_salary")) { score.Remove("teacher_payments"); Add("expenses", 4); }
        return score;
    }

    // ══ building the request ════════════════════════════════════════════════
    static readonly Dictionary<string, (string Category, string Time)> DefaultGroups = new()
    {
        ["collections"] = ("payment_mode", "auto"), ["fee_dues"] = ("class", ""), ["students"] = ("class", "month"), ["attendance"] = ("class", "auto"),
        ["marks"] = ("subject", "month"), ["rankings"] = ("", ""), ["expenses"] = ("category", "auto"), ["income_expense"] = ("", "auto"),
        ["teacher_payments"] = ("faculty", "month"), ["teacher_attendance"] = ("faculty", "auto"), ["lectures"] = ("faculty", "day"),
        ["fee_followups"] = ("outcome", "auto"), ["study_followups"] = ("result", "auto"), ["tasks"] = ("status", "month"),
        ["faculty"] = ("designation", ""), ["discontinued"] = ("reason", "month"), ["birthdays"] = ("class", "month"), ["logins"] = ("role", "day"),
    };

    static string AutoTime(DateRange? r) => r != null && (r.To - r.From).TotalDays <= 45 ? "day" : "month";

    QuerySpec Build(string key, QuestionText q, Found f, Plan plan, QuerySpec spec, bool compareWord, bool reportWord)
    {
        var ds = SchoolCatalog.Find(key)!;
        spec.Dataset = key;

        void SetFilter(string field, string op, string? label, params string[] values)
        {
            spec.Filters.RemoveAll(x => x.Field == field);
            spec.Filters.Add(new Filter(field, op, values) { Label = label });
        }

        // ── names found in the question ────────────────────────────────
        var wanted = new List<(string Field, bool Negated, List<string> Values)>();
        foreach (var e in f.Entities)
        {
            var target = e.Candidates.FirstOrDefault(c => ds.Field(c.Field) != null);
            if (target.Field == null)
            {
                if (!e.Soft) plan.Warnings.Add($"'{e.Label}' is report ({ds.Title}) par lagu nahi hota, isliye is par filter NAHI hua.");
                continue;
            }
            // "salary" naming the whole report is not a category filter
            if (e.Soft && key is "teacher_payments") continue;
            var i = wanted.FindIndex(w => w.Field == target.Field && w.Negated == e.Negated);
            if (i < 0) wanted.Add((target.Field, e.Negated, target.Values.ToList()));
            else wanted[i].Values.AddRange(target.Values.Except(wanted[i].Values).ToList());
        }
        foreach (var (field, negated, values) in wanted)
        {
            var op = field is "receipt_no" or "admission_no" or "expense_no" or "collected_by" or "followed_by" or "entered_by" or "marked_by" or "assigned_to" ? "contains"
                : values.Count > 1 ? (negated ? "notin" : "in") : negated ? "neq" : "eq";
            if (op == "contains" && negated) { plan.Warnings.Add($"'{string.Join(", ", values)}' ko chhodkar wala filter abhi nahi banta."); continue; }
            SetFilter(field, op, null, values.ToArray());
        }
        if (f.Students.Count > 0)
        {
            var label = string.Join(", ", f.Students.Select(s => s.Name).Take(3)) + (f.Students.Count > 3 ? $" +{f.Students.Count - 3}" : "");
            if (ds.Field("student_id") != null)
            {
                SetFilter("student_id", "in", label, f.Students.Select(s => s.Id.ToString()).ToArray());
                if (f.Students.Count > 1) plan.Warnings.Add($"{f.Students.Count} students ka naam match hua: {label}. Ek student ke liye poora naam likhein.");
            }
            else plan.Warnings.Add($"Student '{label}' is report par lagu nahi hota.");
        }
        if (f.Faculty.Count > 0)
        {
            var label = string.Join(", ", f.Faculty.Select(s => s.Name));
            if (ds.Field("faculty_id") != null) SetFilter("faculty_id", "in", label, f.Faculty.Select(s => s.Id.ToString()).ToArray());
            else if (ds.Field("teacher") != null) SetFilter("teacher", "contains", label, f.Faculty.Select(s => s.Name.Split(' ')[0]).ToArray());
            else plan.Warnings.Add($"Teacher '{label}' is report par lagu nahi hota.");
        }

        // ── dates ──────────────────────────────────────────────────────
        var ranges = f.Dates.ToList();
        // "income vs expense" / "boys vs girls" compare two things, not two periods
        if (compareWord && ranges.Count == 1 && key != "income_expense" && !q.Has(@"boys?|girls?|ladke|ladkiya\w*"))
        {
            var r = ranges[0];
            var monthLong = r.From.Day == 1 && r.To == r.From.AddMonths(1).AddDays(-1);
            ranges.Insert(0, monthLong ? new DateRange(r.From.AddMonths(-1), r.From.AddDays(-1))
                                       : new DateRange(r.From.AddDays(-((r.To - r.From).Days + 1)), r.From.AddDays(-1)));
        }
        if (ranges.Count > 0)
        {
            if (ds.DateHandledBySource)
            {
                spec.DateRange = new DateRange(ranges.Min(r => r.From), ranges.Max(r => r.To), ranges.Count == 1 ? ranges[0].Label : null);
                if (!f.Flags.Contains("not_paid") && !f.Flags.Contains("never_paid"))
                    plan.Warnings.Add("Pending fees aaj ki position hai — date se sirf 'Paid In Period' column banta hai. Us period ki collection ke liye 'collection' puchiye.");
            }
            else if (f.Flags.Contains("next_followup") && ds.Field("next_date") != null)
            {
                SetFilter("next_date", "between", "Next follow-up " + ranges[0].Text, ranges[0].From.ToString("yyyy-MM-dd"), ranges[0].To.ToString("yyyy-MM-dd"));
                spec.DateRange = null;
            }
            else if (ds.DateField == null) plan.Warnings.Add($"{ds.Title} par date filter nahi lagta, isliye date ignore hui.");
            else if (ranges.Count >= 2) { spec.Compare = ranges.OrderBy(r => r.From).Take(6).ToList(); spec.DateRange = null; }
            else { spec.DateRange = ranges[0]; spec.Compare.Clear(); }
        }

        // ── grouping ───────────────────────────────────────────────────
        var groups = new List<string>();
        foreach (var g in f.Groups)
        {
            var name = g;
            if (SqlCompiler.TimeGroups.Contains(name))
            {
                if (ds.DateField != null) groups.Add(name);
                else plan.Warnings.Add($"{ds.Title} me date wise report nahi banti.");
                continue;
            }
            if (name == "faculty" && ds.Field("faculty") == null) name = ds.Field("teacher") != null ? "teacher" : "collected_by";
            if (name == "mode") name = ds.Field("payment_mode") != null ? "payment_mode" : "mode";
            if (name == "category" && ds.Field("category") == null) name = "fee_type";
            if (name == "type" && ds.Field("type") == null) name = ds.Field("kind") != null ? "kind" : "source";
            if (name == "student" && ds.Field("student") == null && ds.Field("student_name") != null) name = "student_name";
            if (name == "status" && ds.Field("status") == null) name = ds.Field("fee_status") != null ? "fee_status" : ds.Field("paid_status") != null ? "paid_status" : "student_status";
            if (ds.Field(name) is { Groupable: true } field) groups.Add(field.Key);
            else plan.Warnings.Add($"{ds.Title} me '{name.Replace('_', ' ')}' wise report nahi banti.");
        }
        if (groups.Count > 0) { spec.GroupBy = groups.Take(2).ToList(); spec.Sort = null; spec.Having.Clear(); }
        if (f.Chart != null) spec.Chart = f.Chart == "auto" ? null : f.Chart;

        StatusFilters(ds, q, f, spec, SetFilter, plan);
        NumberConditions(ds, q, f, spec, SetFilter, plan);

        // a chart (or a money report over a period) needs something to group by
        var wantsGroups = spec.GroupBy.Count == 0 && spec.Compare.Count == 0 &&
                          (f.Chart != null || (reportWord && key is "collections" or "expenses" or "income_expense") ||
                           (key == "income_expense" && !q.Has(@"list|detail|details|entries")));
        if (wantsGroups)
        {
            var (category, time) = DefaultGroups[key];
            var timeGroup = time == "auto" ? AutoTime(spec.DateRange) : time;
            var useTime = ds.DateField != null && timeGroup.Length > 0 &&
                          (f.Chart == "line" || key == "income_expense" ||
                           (f.Chart != "pie" && spec.DateRange != null && spec.DateRange.From != spec.DateRange.To && key is "collections" or "attendance" or "expenses" or "logins"));
            var chosen = useTime ? timeGroup : category;
            if (chosen.Length > 0) spec.GroupBy.Add(chosen);
        }
        if (spec.GroupBy.Count == 0 && spec.Having.Count > 0) spec.GroupBy.Add("student");

        // ── top / bottom / latest ──────────────────────────────────────
        if (f.Latest && ds.DateField != null) { spec.Sort = new SortSpec("date", true); spec.Limit = f.Top ?? spec.Limit ?? 10; }
        else if (f.Direction != 0 || f.Top != null)
        {
            var desc = f.Direction >= 0;
            if (key == "attendance" && spec.GroupBy.Count == 0) spec.GroupBy.Add("student");
            var metric = (key, q) switch
            {
                ("fee_dues", _) when q.Has(@"total\s+fees?") => "total",
                ("fee_dues", _) when q.Has(@"paid|jama|bhari") => "paid_total",
                ("fee_dues", _) => "pending",
                ("attendance", _) when f.Flags.Contains("absent") => "absent",
                ("attendance", _) when f.Flags.Contains("late") => "late",
                ("attendance", _) when f.Flags.Contains("present") => "present",
                _ => spec.Metrics.FirstOrDefault() ?? ds.DefaultMetrics[0],
            };
            // "who was absent the most": count entries, not distinct students
            if (spec.GroupBy.Contains("student") && metric is "absent" or "late" or "present")
                spec.Metrics = new() { metric, "attendance_pct", "entries" };
            var sortBy = metric;
            if (spec.GroupBy.Count == 0)
                sortBy = key switch
                {
                    "fee_dues" => metric == "total" ? "total_fees" : metric == "paid_total" ? "paid" : "balance",
                    "collections" => "net_amount", "marks" or "rankings" => "pct", "expenses" or "teacher_payments" => "amount",
                    "faculty" => "salary", "discontinued" => "pending", "teacher_attendance" => "hours",
                    _ => ds.DefaultSort?.By ?? "date",
                };
            if (spec.GroupBy.Count > 0 && spec.Metrics.Count > 0 && !spec.Metrics.Contains(metric)) sortBy = spec.Metrics[0];
            // a time series stays in time order unless a "top" was asked
            spec.Sort = new SortSpec(sortBy, desc);
            if (f.Top != null) spec.Limit = f.Top;
            else if (spec.GroupBy.Count == 0 || spec.GroupBy.Contains("student")) spec.Limit = 10;
        }
        if (f.Top is 0) spec.Limit = null;
        return spec;
    }

    void StatusFilters(Dataset ds, QuestionText q, Found f, QuerySpec spec, Action<string, string, string?, string[]> set, Plan plan)
    {
        bool Flag(string x) => f.Flags.Contains(x);
        var key = ds.Key;

        if (Flag("female") != Flag("male") && ds.Field("gender") != null)
            set("gender", "in", Flag("female") ? "Girls" : "Boys", Flag("female") ? new[] { "Female", "F", "Girl" } : new[] { "Male", "M", "Boy" });

        if (Flag("with_inactive")) { spec.RemovedDefaults = new() { "active", "year", "active_staff" }; spec.Filters.RemoveAll(x => x.Field is "student_status" or "status"); }
        else if (Flag("inactive"))
        {
            if (key == "faculty") set("status", "neq", "Inactive staff", new[] { "Active" });
            else if (ds.Field("student_status") != null && key != "fee_dues")
            {
                set("student_status", "neq", "Inactive students", new[] { "Active" });
                spec.RemovedDefaults = new() { "year" };
            }
            else plan.Warnings.Add("Is report me sirf active students aate hain.");
        }

        if (q.Has(@"discount|chhoot|concession") && !q.Has(V.PendingWords))
        {
            if (key == "fee_dues")
            {
                set("discount", "gt", "Jinko discount mila", new[] { "0" });
                spec.Metrics = new() { "discount_total", "students", "total", "paid_total" };
                spec.Sort = new SortSpec("discount", true);
            }
            else if (key == "collections") spec.Metrics = new() { "discount_total", "collected", "receipts" };
        }
        if (q.Has(@"late\s+fine|penalty") && key == "collections") spec.Metrics = new() { "late_fine_total", "collected", "receipts" };

        switch (key)
        {
            case "attendance":
                var status = new[] { ("absent", "Absent"), ("present", "Present"), ("late", "Late") }.Where(s => Flag(s.Item1)).ToList();
                if (status.Count == 1)
                {
                    var (flag, value) = status[0];
                    // a percentage question needs every entry, not only one status
                    var needsAll = f.Conditions.Any(c => c.Percent) || q.Has(@"percentage|percent|%") || f.Direction != 0;
                    if (!needsAll)
                    {
                        set("status", "eq", null, new[] { value });
                        spec.Filters.RemoveAll(x => x.Field == "present_that_day");
                        if (flag == "absent") set("present_that_day", "eq", "Poore din absent", new[] { "0" });
                        spec.Metrics = flag == "late" ? new() { "late" } : new() { flag + "_students", flag };
                        if (spec.DateRange == null && spec.Compare.Count == 0 && f.Students.Count == 0 && !spec.GroupBy.Any(SqlCompiler.TimeGroups.Contains))
                            spec.DateRange = new DateRange(today, today, "Aaj");
                    }
                }
                else if (status.Count > 1) { spec.Filters.RemoveAll(x => x.Field is "status" or "present_that_day"); spec.Metrics = new(); if (spec.GroupBy.Count == 0) spec.GroupBy.Add("status"); }
                break;

            case "fee_dues":
                var pendingAsked = q.Has(V.PendingWords) || Flag("not_paid") || Flag("unpaid");
                if (Flag("never_paid")) set("fee_status", "eq", "Ek bhi payment nahi", new[] { "Unpaid" });
                else if (Flag("fee_not_set")) set("fee_status", "eq", null, new[] { "Fee not set" });
                else if (Flag("partial")) set("fee_status", "eq", null, new[] { "Partial" });
                else if (Flag("cleared") || (Flag("paid") && !pendingAsked && !q.Has(@"total|kitn\w*"))) { set("balance", "lte", "Poori fees jama", new[] { "0" }); set("total_fees", "gt", "Fee set hai", new[] { "0" }); spec.Sort = new SortSpec("student", false); }
                else if (pendingAsked && spec.GroupBy.Count == 0) set("balance", "gt", "Pending baki", new[] { "0" });
                if (Flag("not_paid") && spec.DateRange != null) set("paid_in_period", "eq", $"{spec.DateRange.Text} me koi payment nahi", new[] { "0" });
                break;

            case "teacher_payments":
                if (Flag("unpaid") || q.Has(V.PendingWords) || Flag("not_paid")) set("paid_status", "eq", null, new[] { "Unpaid" });
                else if (Flag("paid")) set("paid_status", "eq", null, new[] { "Paid" });
                break;
            case "lectures":
                if (Flag("completed")) set("status", "eq", null, new[] { "Completed" });
                else if (Flag("cancelled")) set("status", "eq", null, new[] { "Cancelled" });
                else if (Flag("scheduled") && q.Has(@"upcoming|status\s+scheduled|scheduled\s+status")) set("status", "eq", null, new[] { "Scheduled" });
                break;
            case "tasks":
                if (q.Has(V.PendingWords)) set("status", "eq", null, new[] { "Pending" });
                else if (Flag("completed")) set("status", "eq", null, new[] { "Completed" });
                break;
            case "marks":
                if (Flag("failed") != Flag("passed")) set("result", "eq", null, new[] { Flag("failed") ? "Fail" : "Pass" });
                break;
            case "logins":
                if (Flag("failed")) set("result", "eq", null, new[] { "Failed" });
                else if (Flag("success")) set("result", "eq", null, new[] { "Success" });
                break;
            case "expenses":
                if (Flag("without_salary")) set("source", "eq", "Salary ke bina", new[] { "Expense" });
                break;
            case "fee_followups" or "study_followups":
                if (Flag("next_followup") && f.Dates.Count == 0)
                {
                    set("next_date", "lte", "Follow-up due (aaj tak)", new[] { today.ToString("yyyy-MM-dd") });
                    spec.Sort = new SortSpec("next_date", false);
                }
                break;
        }
    }

    static void NumberConditions(Dataset ds, QuestionText q, Found f, QuerySpec spec, Action<string, string, string?, string[]> set, Plan plan)
    {
        if (f.Conditions.Count == 0) return;
        spec.Having.Clear();
        foreach (var c in f.Conditions)
        {
            var values = c.Upper == null ? new[] { c.Value.ToString(Fmt.Inv) } : new[] { c.Value.ToString(Fmt.Inv), c.Upper.Value.ToString(Fmt.Inv) };
            if (ds.Key == "attendance")
            {
                if (!spec.GroupBy.Contains("student") && spec.GroupBy.Count == 0) spec.GroupBy.Add("student");
                var metric = c.Percent || q.Has(@"attendance|hazri|hajri") && !q.Has(@"din|days|bar|times") ? "attendance_pct"
                    : f.Flags.Contains("absent") ? "absent" : f.Flags.Contains("present") ? "present" : "attendance_pct";
                AddHaving(spec, metric, c);
                spec.Metrics = new() { metric, "present", "absent", "entries" };
                spec.Metrics = spec.Metrics.Distinct().ToList();
                spec.Sort = new SortSpec(metric, c.Op == "gt");
                continue;
            }
            var field = ds.Key switch
            {
                "fee_dues" => q.Has(@"total\s+fees?") ? "total_fees" : q.Has(@"paid|jama|bhari") && !q.Has(V.PendingWords) ? "paid" : "balance",
                "collections" => "net_amount",
                "marks" or "rankings" => c.Percent || c.Value <= 100 && q.Has(@"percentage|percent|%") ? "pct" : ds.Key == "marks" ? "obtained" : c.Value <= 100 ? "pct" : "obtained",
                "expenses" or "teacher_payments" => "amount",
                "faculty" => "salary",
                "discontinued" => "pending",
                "teacher_attendance" => "hours",
                "birthdays" => "age",
                "fee_followups" => "promised_amount",
                _ => null,
            };
            if (field == null || (c.Percent && ds.Field(field)?.Type != FieldType.Percent))
            {
                plan.Warnings.Add($"Condition '{c.Value:0.##}{(c.Percent ? "%" : "")}' is report par lagu nahi ho saki.");
                continue;
            }
            if (spec.GroupBy.Count > 0)
            {
                var metric = field switch
                {
                    "balance" => "pending", "total_fees" => "total", "paid" => "paid_total", "net_amount" => "collected",
                    "pct" => "avg_pct", "amount" => "total", _ => null,
                };
                if (metric != null && ds.Metric(metric) != null) { AddHaving(spec, metric, c); continue; }
            }
            spec.Filters.RemoveAll(x => x.Field == field && x.Label == null && x.Op is "gt" or "lt" or "between" && f.Conditions.Count == 1);
            spec.Filters.Add(new Filter(field, c.Op, values));
        }
    }

    static void AddHaving(QuerySpec spec, string metric, Condition c)
    {
        if (c.Op == "between")
        {
            spec.Having.Add(new Having(metric, "gte", c.Value));
            spec.Having.Add(new Having(metric, "lte", c.Upper!.Value));
        }
        else spec.Having.Add(new Having(metric, c.Op, c.Value));
    }

    // ══ overviews ═══════════════════════════════════════════════════════════
    void Overview(Found f, Plan plan)
    {
        var todayRange = new DateRange(today, today, "Aaj");
        var month = new DateRange(new DateTime(today.Year, today.Month, 1), new DateTime(today.Year, today.Month, 1).AddMonths(1).AddDays(-1), "Is mahine");
        var range = f.Dates.Count > 0 ? f.Dates[0] : month;
        var day = f.Dates.Count > 0 ? f.Dates[0] : todayRange;
        void Add(string title, QuerySpec s)
        {
            foreach (var e in f.Entities)
            {
                var c = e.Candidates.FirstOrDefault(x => SchoolCatalog.Find(s.Dataset)!.Field(x.Field) != null);
                if (c.Field != null) s.Filters.Add(new Filter(c.Field, c.Values.Count > 1 ? "in" : "eq", c.Values.ToArray()));
            }
            plan.Queries.Add(new PlannedQuery(title, s));
        }
        Add("Students", new QuerySpec { Dataset = "students", GroupBy = { "class" }, Chart = "none" });
        Add("Attendance", new QuerySpec { Dataset = "attendance", DateRange = day, GroupBy = { "class" }, Chart = "none" });
        Add("Fee Collection", new QuerySpec { Dataset = "collections", DateRange = range, GroupBy = { AutoTime(range) } });
        Add("Fees Position", new QuerySpec { Dataset = "fee_dues", GroupBy = { "class" } });
        Add("Expenses", new QuerySpec { Dataset = "expenses", DateRange = range, GroupBy = { "category" } });
    }

    void StudentProfile(QuestionText q, Found f, Plan plan)
    {
        if (f.Students.Count > 5)
        {
            plan.Queries.Add(new PlannedQuery("Students", new QuerySpec
            {
                Dataset = "students", RemovedDefaults = { "active", "year" },
                Filters = { new Filter("student_id", "in", f.Students.Select(s => s.Id.ToString()).ToArray()) { Label = $"{f.Students.Count} matching names" } },
            }));
            plan.Warnings.Add($"{f.Students.Count} students match hue — poora naam likhein to profile dikhegi.");
            return;
        }
        var label = string.Join(", ", f.Students.Select(s => s.Name));
        Filter Who() => new("student_id", "in", f.Students.Select(s => s.Id.ToString()).ToArray()) { Label = label };
        QuerySpec Spec(string dataset) => new() { Dataset = dataset, Filters = { Who() }, RemovedDefaults = { "active", "year" } };

        plan.Queries.Add(new PlannedQuery("Student Details", Spec("students")));
        plan.Queries.Add(new PlannedQuery("Fees Position", Spec("fee_dues")));
        var att = Spec("attendance"); att.GroupBy.Add("month"); att.Chart = "none"; att.DateRange = f.Dates.FirstOrDefault();
        plan.Queries.Add(new PlannedQuery("Attendance", att));
        var pay = Spec("collections"); pay.DateRange = f.Dates.FirstOrDefault();
        plan.Queries.Add(new PlannedQuery("Fee Payments", pay));
        var marks = Spec("marks"); marks.DateRange = f.Dates.FirstOrDefault();
        plan.Queries.Add(new PlannedQuery("Test Marks", marks));
    }
}
