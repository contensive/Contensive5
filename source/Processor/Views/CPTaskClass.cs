
using System;
using System.Data;
using Contensive.BaseClasses;
using Contensive.BaseModels;

namespace Contensive.Processor {
    /// <summary>
    /// Implements CPTaskBaseClass. Provides background task status queries.
    /// </summary>
    public class CPTaskClass : CPTaskBaseClass {
        //
        private readonly CPClass cp;
        //
        public CPTaskClass(CPClass cp) => this.cp = cp;
        //
        /// <summary>
        /// Get the status of a background task by its id.
        /// Returns null if the task id is not found.
        /// Query the database directly because tasks are updated out-of-process
        /// by the task runner (cc.exe --runTask), so the model cache will be stale.
        /// </summary>
        public override TaskStatusModel GetStatus(int taskId) {
            if (taskId <= 0) { return null; }
            using var dt = cp.Db.ExecuteQuery($"select dateStarted, dateCompleted, failMessage, downloadPathFilename from cctasks where id={taskId}");
            if (dt?.Rows == null || dt.Rows.Count == 0) { return null; }
            DataRow row = dt.Rows[0];
            return new TaskStatusModel {
                dateStarted = row["dateStarted"] == DBNull.Value ? null : (DateTime?)row["dateStarted"],
                dateCompleted = row["dateCompleted"] == DBNull.Value ? null : (DateTime?)row["dateCompleted"],
                failMessage = row["failMessage"]?.ToString(),
                downloadPathFilename = row["downloadPathFilename"]?.ToString()
            };
        }
    }
}
