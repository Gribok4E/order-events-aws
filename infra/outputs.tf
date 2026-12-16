output "table_name" {
  description = "Name of the orders table. Set it as Orders__TableName."
  value       = aws_dynamodb_table.orders.name
}

output "topic_arn" {
  description = "ARN of the event topic. Set it as Orders__TopicArn."
  value       = aws_sns_topic.order_events.arn
}

output "worker_queue_url" {
  description = "URL of the queue the worker reads."
  value       = aws_sqs_queue.worker.url
}

output "worker_dlq_url" {
  description = "URL of the dead-letter queue."
  value       = aws_sqs_queue.worker_dlq.url
}

output "worker_function_name" {
  description = "Name of the worker function."
  value       = aws_lambda_function.worker.function_name
}

output "api_policy_arn" {
  description = "ARN of the IAM policy for the role that runs the API."
  value       = aws_iam_policy.api.arn
}
