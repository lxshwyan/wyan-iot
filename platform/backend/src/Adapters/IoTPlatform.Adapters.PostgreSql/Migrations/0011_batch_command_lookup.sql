CREATE INDEX ix_batch_command_tasks_command_ids ON batch_command_tasks USING gin (command_ids);
