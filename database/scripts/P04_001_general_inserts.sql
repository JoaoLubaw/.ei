-- General inserts for the database.

--- Insert the loyalty programs into the database.
INSERT INTO public.loyalty_program (loyalty_program_name, loyalty_program_brand_primary_color, loyalty_program_brand_secondary_color) VALUES
    ('Esfera',         '#CC0000', '#000000'),
    ('Dotz',          '#000000', '#FF4F0D'),
    ('Livelo',        '#FF0066', '#151F4F'),
    ('Inter Loop',    '#EA7100', '#FFFFFF'),
    ('XP Investimentos', '#000000', '#FFFFFF'),
    ('Átomos',        '#2D2D2D', '#FFFFFF'),
    ('Smiles',        '#EB7F02', '#FFFFFF'),
    ('Latam Pass',    '#1B0088', '#ED1550'),
    ('Azul Fidelidade',      '#18B4E9', '#5061AA'),
    ('Itaú',          '#18B4E9', '#FFFFFF'),
    ('Caixa',         '#015CA9', '#F59700'),
    ('Stix',          '#FFFFFF', '#9D45E8'),
    ('Outro',         '#888888', '#FFFFFF')
;

INSERT INTO public.configuration 
	(configuration_name, configuration_description, configuration_value, configuration_type) 
VALUES 
	('jwt_expiration_time', 'JWT access token expiration time', '30', 1),
	('notification_time', 'Time of day to send notifications for overdue transactions (HH:mm)', '12:00', 6)
;	

-- Versions insertions.
-- Keep in sync with database/migrations: a fresh database is created directly at the latest version,
-- so every migrate_<from>_to_<to>.sql must also be applied to these baseline scripts and listed here.
INSERT INTO public.db_version (version_number, version_notes) VALUES
    ('1.0.0', 'First database version.'),
    ('1.0.1', 'Date-time columns converted to timestamptz')
;
