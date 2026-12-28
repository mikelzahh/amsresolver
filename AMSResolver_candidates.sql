-- AMSResolver. amos_ii. Read-only diagnostics, one result per channel.
-- Bind @From and @To as date in the client. The range is [From, To).
-- Results are current-state candidates dated by business fields, not exchange obligations.
SELECT '217' AS channel, 'WorkOrderID' AS grain, COUNT_BIG(*) AS candidate_rows, COUNT_BIG(DISTINCT wo.WorkOrderID) AS distinct_keys, COUNT_BIG(DISTINCT wo.WorkOrderID) AS related_orders FROM amos.WorkOrder wo WHERE wo.IssuedDate >= @From AND wo.IssuedDate < @To AND wo.DeptExecutor IN (1000000013,1000000104) AND wo.JobConditionID <> 999000000013 AND wo.DueDate IS NOT NULL AND wo.WOStatus IN (6,7);

SELECT '219' AS channel, '(MaintLogID, LogID)' AS grain, COALESCE(SUM(c.cnt),0) AS candidate_rows, COUNT_BIG(*) AS distinct_keys, COUNT_BIG(DISTINCT c.WorkOrderID) AS related_orders, COALESCE(SUM(CASE WHEN c.MaintLogID IS NULL THEN c.cnt ELSE 0 END),0) AS rows_without_event_key FROM (SELECT spl.MaintLogID,spl.LogID,wo.WorkOrderID,COUNT_BIG(*) AS cnt FROM amos.SparePartLog spl JOIN amos.WorkOrder wo ON wo.WorkOrderID=spl.WorkOrderID WHERE spl.TransDate >= @From AND spl.TransDate < @To AND ((wo.WOStatus=8 AND wo.Filed=1 AND wo.WorkflowStatusID=999000000005) OR wo.WorkflowStatusID=1000000019) AND wo.SpareTypeContractor=0 AND spl.TransCode=-1 AND wo.IssuedDate > '20260901' GROUP BY spl.MaintLogID,spl.LogID,wo.WorkOrderID) c;

SELECT '220' AS channel, '(MaintLogID, LogDiscID)' AS grain, COALESCE(SUM(c.cnt),0) AS candidate_rows, COUNT_BIG(*) AS distinct_keys, COUNT_BIG(DISTINCT c.WorkOrderID) AS related_orders FROM (SELECT ml.MaintLogID,ld.LogDiscID,wo.WorkOrderID,COUNT_BIG(*) AS cnt FROM amos.MaintenanceLog ml JOIN amos.LogDiscipline ld ON ld.MaintLogID=ml.MaintLogID JOIN amos.WorkOrder wo ON wo.WorkOrderID=ml.WorkOrderID JOIN amos.Rank r ON r.RankID=ld.RankID WHERE ml.DateDone >= @From AND ml.DateDone < @To AND wo.WOStatus=7 AND wo.DeptExecutor IN (1000000013,1000000104) AND wo.MaintTypeID=999000000001 AND r.RankTypeID<>1000000002 AND ml.DateDone>'20260811' GROUP BY ml.MaintLogID,ld.LogDiscID,wo.WorkOrderID) c;

SELECT '217' AS channel, MAX(IssuedDate) AS latest_business_date FROM amos.WorkOrder
UNION ALL SELECT '219', MAX(TransDate) FROM amos.SparePartLog
UNION ALL SELECT '220', MAX(DateDone) FROM amos.MaintenanceLog;
