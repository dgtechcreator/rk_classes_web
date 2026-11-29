namespace SchoolMS.AI.Understanding;

/// <summary>The words the built-in engine knows: which report a word points to, group-by words and filler words.</summary>
internal static class Vocabulary
{
    public const string FeeWords = @"fee|fees|feess|shulk|fis";
    public const string PendingWords = @"pending|pendings|baki|baaki|bakaya|bakaaya|due|dues|outstanding|balance|defaulter|defaulters|udhar|udhaar|remaining|bacha|bachi";
    public const string CollectionWords = @"collection|collections|collected|collect|vasuli|wasooli|jama|received|receive|receipt|receipts|rasid|raseed|payment|payments|aayi|aaye|aaya";
    public const string AttendanceWords = @"attendance|attendence|atendance|attandance|hazri|hajri|haziri|upasthiti|present|absent|absentee|absentees|anupasthit|gairhazir|gair\s+hazir";
    public const string TeacherWords = @"teacher|teachers|faculty|faculties|staff|sir|sirs|maam|madam";

    /// <summary>(dataset, words, weight)</summary>
    public static readonly (string Dataset, string Pattern, int Weight)[] Intents =
    {
        ("collections", @"collection|collections|collected|vasuli|wasooli", 6),
        ("collections", @"received|receive|receipt|receipts|rasid|raseed|jama", 4),
        ("collections", @"payment|payments|transaction|transactions", 3),
        ("collections", @"collect", 5),
        ("fee_dues", @"defaulter|defaulters|outstanding|bakaya|bakaaya", 8),
        ("students", @"admission|admissions|enrolled|enrollment|dakhla|strength", 6),
        ("students", @"student|students|bachche|bacche|bache|bachcha|vidyarthi", 1),
        ("birthdays", @"birthday|birthdays|janmdin|janamdin|bday", 20),
        ("attendance", @"attendance|attendence|atendance|attandance|hazri|hajri|haziri|upasthiti", 7),
        ("attendance", @"present|absent|absentee|absentees|anupasthit|gairhazir|gair\s+hazir|late", 5),
        ("marks", @"marks|mark|result|results|exam|exams|score|scores|test|tests|fail|failed|passed|grade|grades", 5),
        ("rankings", @"topper|toppers|rank|ranks|ranking|rankings|merit", 12),
        ("expenses", @"expense|expenses|kharcha|kharch|kharche|kharchon|spending|spent|spend", 8),
        ("income_expense", @"profit|munafa|net\s+income|kamai|nafa|nuksan|loss|income\s+expense|cash\s*flow|pnl|p\s*&\s*l", 20),
        ("income_expense", @"income|earning|earnings|revenue", 4),
        ("teacher_payments", @"salary|salaries|tankha|tankhwah|tankhwa|pagar|vetan|teacher\s+payments?|faculty\s+payments?|staff\s+payments?", 12),
        ("teacher_attendance", @"teaching\s+hours|teacher\s+hours", 14),
        ("lectures", @"lecture|lectures|timetable|time\s*table|schedule|scheduled", 8),
        ("fee_followups", @"follow\s*-?\s*ups?|followups?|promise|promised|promises", 10),
        ("study_followups", @"oral\s+tests?|study\s+follow\s*-?\s*ups?|parent\s+calls?|studies\s+follow\s*-?\s*ups?", 25),
        ("tasks", @"task|tasks|todo|to\s*-?\s*do", 12),
        ("faculty", @"faculty|faculties|teacher|teachers|staff", 3),
        ("discontinued", @"discontinued|discontinue|dropout|drop\s*outs?|left\s+(?:school|students|institute|classes)|chhod\s+(?:diya|gaye|chuke|di)|band\s+kar\s+diya|chhodne\s+wale", 14),
        ("logins", @"login|logins|log\s+in|logged\s+in|sign\s+in", 14),
    };

    /// <summary>Synonyms of the things a report can be grouped by (order matters: longer phrases first).</summary>
    public static readonly (string Key, string Pattern)[] Dimensions =
    {
        ("payment_mode", @"payment\s*mode|pay\s*mode|paymode|mode\s+of\s+payment"),
        ("fee_type", @"fee\s*type|fees\s*type|fee\s*head|fees\s*head"),
        ("collected_by", @"collected\s*by|collector"),
        ("academic_year", @"academic\s*year|session"),
        ("class", @"classes|class"),
        ("medium", @"medium"),
        ("batch", @"batches|batch"),
        ("month", @"months?|mahine|mahina|maheene"),
        ("week", @"weeks?|hafte|hafta|saptah"),
        ("day", @"days?|dates?|din|roz|tarikh"),
        ("year", @"years?|saal"),
        ("category", @"category|categories|categeory|catagory|cheez|cheezon|chiz"),
        ("subject", @"subjects?|vishay"),
        ("exam", @"exams?|tests?"),
        ("student", @"students?|bachche|bacche|bache"),
        ("faculty", @"teachers?|faculty|sir|staff"),
        ("gender", @"gender"),
        ("status", @"status"),
        ("vendor", @"vendor|party"),
        ("outcome", @"outcome"),
        ("priority", @"priority"),
        ("reason", @"reason"),
        ("city", @"city|area"),
        ("designation", @"designation"),
        ("classroom", @"classroom|room"),
        ("result", @"result"),
        ("mode", @"mode"),
        ("type", @"type"),
        ("platform", @"platform"),
        ("role", @"role"),
        ("assigned_to", @"assignee|assigned\s*to|user"),
    };

    public static readonly HashSet<string> Filler = new(StringComparer.Ordinal)
    {
        // Hinglish
        "ka", "ki", "ke", "ko", "se", "me", "mein", "mai", "main", "mujhe", "muje", "mujhko", "mhuje", "hume", "hame", "humko", "hai", "hain", "he", "ho", "hu", "hoon", "tha", "thi", "the", "thay",
        "aur", "ya", "batao", "bata", "bataye", "batana", "bataiye", "btao", "bta", "dikhao", "dikha", "dikhaye", "dikhana", "dikhado", "dikhaiye", "dekhao", "do", "de", "dedo", "dijiye", "dena",
        "chahiye", "chaiye", "chahie", "karo", "kar", "karke", "kardo", "karna", "nikalo", "nikal", "nikalke", "nikaalo", "dekhna", "dekh", "dekho", "lao", "bhejo",
        "sab", "sabhi", "saare", "sare", "saara", "sara", "pura", "poora", "puri", "poori", "wala", "wale", "wali", "vala", "vale", "vali", "walo", "walon",
        "jo", "jinka", "jinki", "jinke", "jinko", "jisne", "jiska", "jiski", "jinhone", "jisme", "jinme", "kaun", "kon", "kis", "kiska", "kiski", "kiske", "kisne", "kin", "kinka", "kinki", "kya", "kyu", "kab", "kahan", "kaise", "kaunsa", "kaunsi", "konsa", "konsi",
        "liye", "lie", "tak", "wise", "wize", "vise", "hisab", "hisaab", "anusar", "ab", "abhi", "isme", "usme", "isko", "usko", "iska", "uska", "iski", "uski", "iske", "uske", "inka", "unka", "inki", "unki", "inke", "unke", "inko", "unko", "inme", "unme", "un", "in", "yeh", "ye", "woh", "wo", "vo", "yah", "is", "us", "isi", "usi", "wahi", "yahi", "phir", "fir",
        "sirf", "bas", "bhi", "hi", "toh", "to", "na", "ji", "hua", "hui", "hue", "huye", "huwa", "raha", "rahe", "rahi", "gaya", "gaye", "gayi", "gya", "gye", "gyi", "liya", "liye", "diya", "diye", "di", "li", "mila", "mile", "mili", "lagi", "laga", "lage", "bana", "banao", "banaye", "banake", "banado", "kiya", "kiye", "kari",
        "kitne", "kitna", "kitni", "kitnay", "kul", "chahta", "chahti", "chahte", "hun", "sakta", "sakte", "sakti", "kijiye", "kripya", "krke", "kro", "kr", "hoga", "hogi", "honge", "rha", "rhe", "rhi", "ek", "koi", "kuch", "kuchh", "apna", "apne", "apni", "mera", "mere", "meri", "hamara", "hamare",
        // English
        "a", "an", "the", "of", "on", "for", "to", "from", "are", "was", "were", "with", "by", "at", "my", "our", "us", "you", "your", "i", "we", "it", "this", "that", "these", "those", "there", "here", "need", "want", "can", "could", "would", "should", "will", "please", "pls", "plz", "kindly",
        "show", "give", "get", "tell", "display", "fetch", "find", "list", "report", "reports", "data", "details", "detail", "info", "information", "summary", "total", "sum", "count", "number", "no", "all", "every", "each", "and", "or", "record", "records", "entry", "entries", "table", "excel", "download", "export", "print", "view", "check", "see", "generate", "create", "make", "chart", "graph",
        "how", "many", "much", "what", "which", "who", "whom", "where", "when", "have", "has", "had", "been", "be", "being", "did", "does", "done", "per", "wale", "according", "basis", "based", "type", "name", "names", "naam", "wise",
        // school words that never narrow a report
        "school", "classes", "institute", "coaching", "academy", "rk", "amount", "rupees", "rupaye", "rupay", "rs", "money", "paisa", "paise", "phone", "mobile", "contact", "period", "time", "dauran", "during", "me", "mai",
        "new", "naye", "naya", "nayi", "karne", "karte", "karta", "karti", "hone", "hota", "hoti", "hote", "laaye", "laaya", "laye", "laya", "aana", "aani", "aane", "par", "pe", "kisi", "jin", "ne", "parents", "parent", "ke", "chuke", "chuka", "bhar", "late", "fine", "chhoot", "concession", "aisa", "aisi", "aise", "aisey", "average", "avg", "ausat", "yaar", "zara", "jara", "abtak", "current", "chalu", "active", "total", "overall", "complete", "full", "list", "mr", "mrs", "ms", "kaksha", "kitna", "wali", "madad", "help", "jankari", "jaankari", "hisab", "report",
        "kaam", "class", "student", "students",
    };
}
