-- 100 ألف معاملة مع إحالاتها وسجلها، لقياس الأداء بحجم سنوات من العمل. لقاعدة اختبار فقط.
\set n 100000
INSERT INTO transactions (number, origin, owner_unit_id, subject, category, priority, confidentiality, status, created_at, updated_at, completed_at, search_text, is_demo)
SELECT 'س-' || i, CASE WHEN i % 5 = 0 THEN 'Outgoing' ELSE 'Incoming' END, u.ids[1 + i % array_length(u.ids, 1)], s.t, 'اختبار', i % 3, 0, CASE WHEN i % 20 = 0 THEN 'InProgress' ELSE 'Completed' END,
       now() - i * interval '15 minutes', now() - i * interval '15 minutes', CASE WHEN i % 20 = 0 THEN NULL ELSE now() - i * interval '14 minutes' END, 'س-' || i || ' ' || s.t || ' كتاب ' || i, false
FROM generate_series(1, :n) i, (SELECT array_agg(id ORDER BY id) ids FROM units WHERE NOT is_host) u,
LATERAL (SELECT (ARRAY['صيانه بوابات ناظم قاطع', 'تدقيق مخططات محطه ضخ', 'كري وتطهير جدول رييسي', 'تقرير مناسيب المياه', 'كشف موقعي علي تجاوزات'])[1 + i % 5] || ' ' || (i % 997) t) s;
INSERT INTO books (transaction_id, direction, number, book_date, received_date, party, subject, unit_id, created_at)
SELECT id, origin, (id % 9000)::text, created_at::date, created_at::date, 'محافظة بابل', subject, owner_unit_id, created_at FROM transactions WHERE number LIKE 'س-%';
INSERT INTO referrals (transaction_id, from_unit_id, mode, created_at) SELECT id, owner_unit_id, 'Single', created_at FROM transactions WHERE number LIKE 'س-%';
INSERT INTO referral_recipients (referral_id, transaction_id, unit_id, step, requirement, priority, mandatory, status, attempt, created_at, sent_at, delivered_at, opened_at, received_at, started_at, finished_at, due_soon_notified_at, overdue_notified_at)
SELECT r.id, t.id, u.ids[1 + (t.id * 3 + 1) % array_length(u.ids, 1)], 1, 'المطلوب', t.priority, true, CASE WHEN t.completed_at IS NULL THEN 'InProgress' ELSE 'Completed' END, 1, t.created_at, t.created_at, t.created_at, t.created_at, t.created_at, t.created_at, t.completed_at, now(), now()
FROM referrals r JOIN transactions t ON t.id = r.transaction_id, (SELECT array_agg(id ORDER BY id) ids FROM units WHERE NOT is_host) u WHERE t.number LIKE 'س-%';
INSERT INTO transaction_history (transaction_id, unit_id, action, summary, at) SELECT t.id, t.owner_unit_id, a, a, t.created_at FROM transactions t, unnest(ARRAY['Created', 'Referred', 'Received', 'Answered']) a WHERE t.number LIKE 'س-%';
ANALYZE;
