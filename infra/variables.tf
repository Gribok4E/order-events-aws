variable "name" {
  description = "Prefix for the name of every resource."
  type        = string
  default     = "order-events"

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{2,30}$", var.name))
    error_message = "Use 3 to 31 lower-case letters, digits or hyphens, and start with a letter."
  }
}

variable "region" {
  description = "AWS region."
  type        = string
  default     = "eu-central-1"
}

variable "localstack_endpoint" {
  description = "LocalStack address, for example http://localhost:4566. Leave it null for real AWS."
  type        = string
  default     = null
}

variable "worker_publish_dir" {
  description = "Folder with the output of dotnet publish for src/Orders.Worker."
  type        = string
  default     = "../artifacts/worker"
}

variable "lambda_architecture" {
  description = "CPU architecture of the worker function."
  type        = string
  default     = "arm64"

  validation {
    condition     = contains(["arm64", "x86_64"], var.lambda_architecture)
    error_message = "Use arm64 or x86_64."
  }
}

variable "lambda_timeout_seconds" {
  description = "Timeout of one worker invocation."
  type        = number
  default     = 10

  validation {
    condition     = var.lambda_timeout_seconds >= 3 && var.lambda_timeout_seconds <= 900
    error_message = "Use 3 to 900 seconds."
  }
}

variable "lambda_memory_mb" {
  description = "Memory of the worker function."
  type        = number
  default     = 512
}

variable "batch_size" {
  description = "Largest number of messages in one worker invocation."
  type        = number
  default     = 10

  validation {
    condition     = var.batch_size >= 1 && var.batch_size <= 10
    error_message = "Use 1 to 10. A larger batch needs a batching window."
  }
}

variable "queue_visibility_timeout_seconds" {
  description = "Time a received message stays hidden. A failed message is delivered again after it."
  type        = number
  default     = 60

  validation {
    condition     = var.queue_visibility_timeout_seconds >= var.lambda_timeout_seconds
    error_message = "The visibility timeout must not be shorter than lambda_timeout_seconds."
  }
}

variable "max_receive_count" {
  description = "Deliveries of one message before it moves to the dead-letter queue."
  type        = number
  default     = 5

  validation {
    condition     = var.max_receive_count >= 1 && var.max_receive_count <= 1000
    error_message = "Use 1 to 1000."
  }
}

variable "log_retention_days" {
  description = "Days the worker logs are kept."
  type        = number
  default     = 14
}

variable "deletion_protection" {
  description = "Protect the table from deletion."
  type        = bool
  default     = true
}
