/* 85_AiAssistant.sql  -  AI chat box ke liye
   AI chat ko koi naya table / column / procedure NAHI chahiye - wo sirf data PADHTA hai.
   Ye script bhi kuch nahi badalti: sirf jaanchti hai (SELECT only). Live par kitni bhi baar chala sakte hain. */
SET NOCOUNT ON;

-- 1) Compatibility level 130 ya zyada chahiye (STRING_SPLIT, fees pending report)
SELECT name AS DatabaseName, compatibility_level,
       CASE WHEN compatibility_level >= 130 THEN 'OK'
            ELSE 'KAM HAI - neeche section 3 dekhein' END AS Result
FROM sys.databases WHERE name = DB_NAME();

-- 2) Reports ke tables / columns. Khali result = sab theek.
SELECT v.TableName, v.ColumnName, 'MISSING - is table wali report nahi chalegi' AS Problem
FROM (VALUES
 ('AcademicYears',NULL),('Classes',NULL),('Sections',NULL),('Batches',NULL),('Users',NULL),('Subjects',NULL),
 ('Students','AgreedDiscount'),('FeePayments','IsDeleted'),('StudentFees','IsActive'),('FeeTypes',NULL),('PaymentModes',NULL),
 ('Attendance','SessionNo'),('TestMarks',NULL),('Exams','TestDate'),('Expenses','DeletedAt'),('ExpenseCategories',NULL),
 ('TeacherPayments','IsDeleted'),('Faculty','DeletedAt'),('Designations',NULL),('TeacherAttendance','SectionId'),
 ('Lectures','ClassroomId'),('Classrooms',NULL),('FeeFollowups',NULL),('StudyFollowups',NULL),('Tasks',NULL),
 ('DiscontinuedStudents',NULL),('LoginActivity',NULL)
) v(TableName, ColumnName)
WHERE OBJECT_ID(N'dbo.' + v.TableName, 'U') IS NULL
   OR (v.ColumnName IS NOT NULL AND COL_LENGTH(N'dbo.' + v.TableName, v.ColumnName) IS NULL);

/* 3) SIRF tab, jab section 1 me 'KAM HAI' aaye. Pehle database ka backup lein.
      ALTER DATABASE [SchoolManagementDB] SET COMPATIBILITY_LEVEL = 130;
*/

/* 4) OPTIONAL (zyada safety): AI chat ke liye sirf-padhne wala login. Admin (sa) se chalayein, password badlein.
      USE master;
      CREATE LOGIN ai_reader WITH PASSWORD = N'<yahan strong password>';
      USE SchoolManagementDB;
      CREATE USER ai_reader FOR LOGIN ai_reader;
      ALTER ROLE db_datareader ADD MEMBER ai_reader;
   Phir server par appsettings.json ke ConnectionStrings me jodein:
      "AiReadOnly": "Server=...;Database=SchoolManagementDB;User Id=ai_reader;Password=...;TrustServerCertificate=True;"
*/
