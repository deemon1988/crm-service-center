BEGIN;
CREATE TEMP TABLE kpi_check(id int PRIMARY KEY) ON COMMIT DROP;
INSERT INTO staff(login,name,password,role,specialty) VALUES('kpi_fixture','KPI fixture','disabled fixture','tech','Fixture') ON CONFLICT(login) DO NOTHING;
WITH source AS (
 SELECT (SELECT max(id) FROM orders)+100 AS start_id,
        (SELECT min(id) FROM contacts) contact_id,
        (SELECT id FROM staff WHERE login='manager') manager_id,
        (SELECT id FROM staff WHERE login='kpi_fixture') tech_id
), fixtures(position,label,deadline,actual) AS (
 VALUES
  (1,'KPI exact boundary',now()-interval '2 days',now()-interval '2 days'),
  (2,'KPI overdue done',now()-interval '2 days',now()-interval '2 days'+interval '1 second'),
  (3,'KPI not due',now()+interval '2 days',NULL::timestamptz),
  (4,'KPI missing date',NULL::timestamptz,NULL::timestamptz),
  (5,'KPI paused',now()-interval '2 days',now()-interval '2 days'+interval '30 minutes'),
  (6,'KPI overdue pending',now()-interval '2 days',NULL::timestamptz)
), inserted AS (
 INSERT INTO orders(id,contact_id,manager_id,tech_id,kind,work_type,title,channel,received_at,assigned_at,deadline,first_review_at,category,problem,priority)
 SELECT start_id+position,contact_id,manager_id,tech_id,'visit','repair',label,'phone',now()-interval '3 days',now()-interval '3 days',deadline,actual,'Fixture','Fixture data','normal'
 FROM source CROSS JOIN fixtures RETURNING id
)
INSERT INTO kpi_check SELECT id FROM inserted;
INSERT INTO audit(order_id,staff_id,action,details,created_at)
SELECT o.id,o.tech_id,e.action,e.details,e.stamp FROM orders o JOIN kpi_check k USING(id)
CROSS JOIN LATERAL (VALUES
 ('need','{"state":"work"}'::jsonb,o.deadline-interval '2 hours'),
 ('resume','{"state":"parts"}'::jsonb,o.deadline-interval '1 hour')
) e(action,details,stamp)
WHERE o.title='KPI paused';
UPDATE order_counter SET next_number=greatest(next_number,(SELECT max(id)+1 FROM orders));
COMMIT;
