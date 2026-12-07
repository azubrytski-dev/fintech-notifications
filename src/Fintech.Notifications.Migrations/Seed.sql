INSERT INTO clients(id, system_id, name, phone_number)
VALUES (-1, 'a0000000-0000-4000-8000-000000000001', 'Example Customer', '+12025550101')
ON CONFLICT (id) DO NOTHING;

INSERT INTO credits(id, client_id, credit_number, amount, due_date)
VALUES (-1, -1, 'CR-10001', 1250.00, DATE '2030-01-15')
ON CONFLICT (id) DO NOTHING;

INSERT INTO notification_templates(code, version, body)
VALUES
    ('Reminder', 1, 'Hello {Name}, payment of {amount} for credit {Creditnumber} is due on {dueDate}.'),
    ('PaymentNotice', 1, 'Hello {Name}, please arrange payment of {amount} for credit {Creditnumber}, due on {dueDate}.'),
    ('Termination', 1, 'Hello {Name}, this is a termination notice for credit {Creditnumber}, amount {amount}, due on {dueDate}.')
ON CONFLICT (code, version) DO NOTHING;
