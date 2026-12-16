FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /source

COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Orders.Core/Orders.Core.csproj src/Orders.Core/
COPY src/Orders.Api/Orders.Api.csproj src/Orders.Api/
COPY src/Orders.Worker/Orders.Worker.csproj src/Orders.Worker/
RUN dotnet restore src/Orders.Worker/Orders.Worker.csproj \
    && dotnet restore src/Orders.Api/Orders.Api.csproj -a $TARGETARCH

COPY src/ src/
RUN dotnet publish src/Orders.Worker/Orders.Worker.csproj -c Release --no-restore -o /worker \
    && dotnet publish src/Orders.Api/Orders.Api.csproj -c Release -a $TARGETARCH --no-restore -o /app

FROM hashicorp/terraform:1.17.3 AS infra
RUN adduser -D -u 10001 terraform \
    && mkdir /infra /state \
    && chown terraform /infra /state
USER terraform
WORKDIR /infra
COPY --chown=terraform infra/ ./
RUN terraform init -input=false \
    && ln -s /state/terraform.tfstate terraform.tfstate
COPY --from=build /worker /worker
ENTRYPOINT ["terraform", "apply", "-auto-approve", "-input=false", "-var-file=localstack.tfvars", "-var", "worker_publish_dir=/worker"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Orders.Api.dll"]
