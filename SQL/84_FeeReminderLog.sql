-- ============================================================================
-- 84_FeeReminderLog.sql
-- Log of the automatic fee reminders (on a student's next due date, and on the 5th of every month),
-- so each reminder goes only once. The website creates the table itself on first use; running this
-- by hand is optional. Safe to run more than once. Nothing else is changed.
-- ============================================================================
IF OBJECT_ID('dbo.FeeReminderLog', 'U') IS NULL
    CREATE TABLE dbo.FeeReminderLog (
        StudentId   INT           NOT NULL,
        ReminderKey NVARCHAR(60)  NOT NULL,
        Balance     DECIMAL(12,2) NOT NULL,
        SentAt      DATETIME      NOT NULL CONSTRAINT DF_FeeReminderLog_SentAt DEFAULT GETDATE(),
        CONSTRAINT PK_FeeReminderLog PRIMARY KEY (StudentId, ReminderKey)
    );
GO
