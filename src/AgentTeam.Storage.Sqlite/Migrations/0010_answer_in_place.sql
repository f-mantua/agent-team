-- The human's answer in an agent's place (specs/012-answer-for-agent/data-model.md Message.inPlaceOf): JSON list of agent
-- names, else null. Nullable, so an older server goes on reading and writing messages in this database.
ALTER TABLE messages ADD COLUMN in_place_of TEXT;

-- "Is this the question of a permission request?" is asked for every question that may be open or expired.
CREATE INDEX ix_permissions_lead_question ON permissions(project_id, json_extract(permission_json, '$.leadQuestionId'));
