-- ============================================================================
-- 83_RollNumbersPerBatch.sql
-- Roll No now runs 1, 2, 3 ... inside one Class + Medium + Batch (one attendance list).
-- SQL/80 numbered Morning and Evening together, so a Morning list showed gaps (4, 6, 8 ...).
-- Only Students.RollNo of ACTIVE students of the current academic year is changed. The present
-- order is kept; only the gaps are closed. Admission no, fees, marks and attendance are not touched.
-- An active student saved under another academic year is not in the attendance list and keeps the old
-- number; once their year is corrected in Student > Edit, the new web code gives them the next roll.
--
-- IMPORTANT: publish the new web package FIRST, then run this. The old web code refuses to save
-- a student whose roll number is repeated in another batch of the same class and medium.
-- Safe to run more than once.
-- ============================================================================
SET XACT_ABORT ON;

-- Backup of every student's roll before the first run
IF OBJECT_ID('dbo.Students_RollBackup_2026_11_26') IS NULL
    SELECT StudentId, RollNo AS OldRollNo, GETDATE() AS SavedAt
    INTO   dbo.Students_RollBackup_2026_11_26
    FROM   Students;

BEGIN TRANSACTION;

;WITH Numbered AS (
    SELECT StudentId,
           ROW_NUMBER() OVER (
               PARTITION BY ClassId, SectionId, BatchId
               ORDER BY ISNULL(TRY_CAST(LTRIM(RTRIM(RollNo)) AS INT), 2147483647), FullName, StudentId) AS Rn
    FROM   Students
    WHERE  Status = 'Active' AND ClassId IS NOT NULL AND SectionId IS NOT NULL
      AND  AcademicYearId = (SELECT TOP 1 YearId FROM AcademicYears WHERE IsCurrent = 1 ORDER BY YearId DESC)
)
UPDATE s
SET    s.RollNo = CAST(n.Rn AS NVARCHAR(20))
FROM   Students s
JOIN   Numbered n ON n.StudentId = s.StudentId;

COMMIT;

-- Check: every row should show MinRoll = 1 and MaxRoll = Students
SELECT c.ClassName, sec.SectionName, b.BatchName, COUNT(*) AS Students,
       MIN(TRY_CAST(s.RollNo AS INT)) AS MinRoll, MAX(TRY_CAST(s.RollNo AS INT)) AS MaxRoll
FROM   Students s
LEFT JOIN Classes  c   ON c.ClassId     = s.ClassId
LEFT JOIN Sections sec ON sec.SectionId = s.SectionId
LEFT JOIN Batches  b   ON b.BatchId     = s.BatchId
WHERE  s.Status = 'Active'
  AND  s.AcademicYearId = (SELECT TOP 1 YearId FROM AcademicYears WHERE IsCurrent = 1 ORDER BY YearId DESC)
GROUP BY c.ClassName, sec.SectionName, b.BatchName
ORDER BY 1, 2, 3;

-- Undo (only if needed):
-- UPDATE s SET s.RollNo = b.OldRollNo
-- FROM Students s JOIN dbo.Students_RollBackup_2026_11_26 b ON b.StudentId = s.StudentId;
