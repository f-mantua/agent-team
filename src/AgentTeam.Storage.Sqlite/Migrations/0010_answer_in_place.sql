-- The human's answer in an agent's place (specs/012-answer-for-agent/data-model.md Message.inPlaceOf): JSON list of agent
-- names, else null. Nullable, so an older server goes on reading and writing messages in this database.
ALTER TABLE messages ADD COLUMN in_place_of TEXT;
