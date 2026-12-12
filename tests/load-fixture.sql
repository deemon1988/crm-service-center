BEGIN;
WITH users AS (
 INSERT INTO staff(login,name,password,role)
 SELECT 'load_fixture_'||g,'Load fixture '||g,'disabled fixture','manager'
 FROM generate_series(1,20) g RETURNING id
)
SELECT count(*) FROM users;
INSERT INTO orders(id,contact_id,manager_id,kind,work_type,title,channel,received_at,category,problem,priority,deadline)
SELECT 2000000+g,(SELECT min(id) FROM contacts),(SELECT id FROM staff WHERE login='load_fixture_'||((g-1)%20+1)),
 'visit','repair','Нагрузочная заявка '||g,'phone',now(),'Ноутбук','Синтетические данные','normal',now()+interval '1 day'
FROM generate_series(1,50000) g;
UPDATE order_counter SET next_number=greatest(next_number,2050001);
COMMIT;
ANALYZE;
