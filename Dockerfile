FROM bassmaster187/teslalogger-base:1.0.1

ARG TARGETARCH

# timezone / date
RUN echo "Europe/Berlin" > /etc/timezone && dpkg-reconfigure -f noninteractive tzdata

# install packages
RUN echo "TARGETARCH=${TARGETARCH}"  
RUN mkdir -p /etc/lucidapi
RUN mkdir -p /etc/mbapi2020
RUN mkdir -p /etc/teslalogger
RUN mkdir -p /etc/teslalogger/sqlschema
RUN mkdir -p /etc/teslalogger/git/TeslaLogger/Grafana
RUN mkdir -p /etc/teslalogger/git/TeslaLogger/GrafanaDashboards13
RUN mkdir -p /etc/teslalogger/git/TeslaLogger/GrafanaConfig
RUN mkdir -p /etc/teslalogger/git/TeslaLogger/GrafanaPlugins
RUN mkdir -p /etc/teslalogger/OVMS

ENV PATH="/usr/share/dotnet:${PATH}"

COPY lucidapi /etc/lucidapi
COPY mbapi2020 /etc/mbapi2020
COPY TeslaLogger/sqlschema.sql /etc/teslalogger/sqlschema
COPY --chmod=777 --exclude=TeslaLogger/bin/OVMS TeslaLogger/bin /etc/teslalogger/
COPY --chmod=777 OVMSLogger/bin/Debug/net8.0 /etc/teslalogger/OVMS/
COPY TeslaLogger/Grafana /etc/teslalogger/git/TeslaLogger/Grafana
COPY TeslaLogger/GrafanaDashboards13 /etc/teslalogger/git/TeslaLogger/GrafanaDashboards13
COPY TeslaLogger/GrafanaConfig /etc/teslalogger/git/TeslaLogger/GrafanaConfig
COPY TeslaLogger/GrafanaPlugins /etc/teslalogger/git/TeslaLogger/GrafanaPlugins

WORKDIR /etc/teslalogger/Debug/net8.0

ENTRYPOINT ["dotnet", "./TeslaLoggerNET8.dll"]
