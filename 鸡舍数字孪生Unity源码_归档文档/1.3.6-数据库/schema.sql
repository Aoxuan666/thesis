-- ============================================================================
-- 鸡舍数字孪生系统（PoultryTwin）· MySQL 8.x 建库建表脚本 (schema.sql)
-- 归档编号: 1.3.6 数据库
-- 引擎/字符集: InnoDB | utf8mb4 | utf8mb4_unicode_ci
--
-- 说明:
--   1. Unity 源码包本身不含原生数据库导出文件，本脚本严格依据以下源码逆向整理:
--      - Resources/DatabaseQueryConfig.json
--      - Resources/MonitoringPointConfig.json
--      - Script/Database/DatabaseTableClient.cs & DatabaseTableTypes.cs
--      - Script/shiyanshi/RobotBackendMotionClient.cs & RobotOpenApiClient.cs
--      - Script/yichangweizhi/AbnormalChickenApiClient.cs & AbnormalVisualizer.cs
--      - Script/FixedMonitoringPointApiClient.cs & MonitoringPointTypes.cs
--   2. [源码直接引用] 表示表名及核心列名在源码配置中显式出现；
--      [由API DTO推断] 表示表结构依据客户端接收/解析 DTO 字段逆向整理，
--      导入生产库前请与后端实际物理表名和字段定义核对。
-- ============================================================================

CREATE DATABASE IF NOT EXISTS poultry_twin
  DEFAULT CHARACTER SET utf8mb4
  DEFAULT COLLATE utf8mb4_unicode_ci;

USE poultry_twin;

-- ----------------------------------------------------------------------------
-- 1. [源码直接引用] sys_dict_data — 系统字典表
-- 出处: Resources/DatabaseQueryConfig.json (id="dict"), DatabaseTableDemo.cs
-- ----------------------------------------------------------------------------
DROP TABLE IF EXISTS sys_dict_data;
CREATE TABLE sys_dict_data (
  dict_code   BIGINT       NOT NULL AUTO_INCREMENT COMMENT '字典编码',
  dict_label  VARCHAR(64)  NOT NULL                COMMENT '字典标签',
  dict_value  VARCHAR(64)  NOT NULL                COMMENT '字典键值',
  dict_type   VARCHAR(128) NOT NULL                COMMENT '字典类型(如 sys_normal_disable)',
  status      CHAR(1)      NOT NULL DEFAULT '0'    COMMENT '状态(0正常 1停用)',
  PRIMARY KEY (dict_code),
  KEY idx_dict_type (dict_type)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='系统字典表[源码直接引用]';

-- ----------------------------------------------------------------------------
-- 2. [源码直接引用] sys_client — RuoYi-Vue-Plus 登录客户端表
-- 出处: Script/shiyanshi/RobotBackendMotionClient.cs L47 (clientId / grantType)
-- ----------------------------------------------------------------------------
DROP TABLE IF EXISTS sys_client;
CREATE TABLE sys_client (
  client_id     VARCHAR(64)  NOT NULL              COMMENT '客户端ID(登录请求与clientid请求头)',
  client_key    VARCHAR(32)  DEFAULT NULL          COMMENT '客户端Key',
  client_secret VARCHAR(255) DEFAULT NULL          COMMENT '客户端密钥',
  grant_type    VARCHAR(255) NOT NULL DEFAULT 'password' COMMENT '授权类型(password等)',
  device_type   VARCHAR(32)  DEFAULT 'pc'          COMMENT '设备类型',
  status        CHAR(1)      NOT NULL DEFAULT '0'  COMMENT '状态(0正常 1停用)',
  PRIMARY KEY (client_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='系统授权客户端表[源码直接引用]';

-- ----------------------------------------------------------------------------
-- 3. [源码直接引用] sys_house — 鸡舍栋舍表
-- 出处: Resources/DatabaseQueryConfig.json (id="house")
-- ----------------------------------------------------------------------------
DROP TABLE IF EXISTS sys_house;
CREATE TABLE sys_house (
  house_code  VARCHAR(16)  NOT NULL                COMMENT '栋舍编号(接口实测返回字符串如 "50")',
  house_name  VARCHAR(64)  DEFAULT NULL            COMMENT '栋舍名称',
  status      CHAR(1)      NOT NULL DEFAULT '0'    COMMENT '状态(0正常 1停用)',
  tenant_id   VARCHAR(20)  NOT NULL DEFAULT '000000' COMMENT '租户ID',
  create_time DATETIME     DEFAULT CURRENT_TIMESTAMP COMMENT '创建时间',
  PRIMARY KEY (house_code),
  KEY idx_house_tenant (tenant_id, house_code)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='鸡舍栋舍表[源码直接引用]';

-- ----------------------------------------------------------------------------
-- 4. [源码直接引用] robot_info — 巡检机器人与栋舍绑定表
-- 出处: Resources/DatabaseQueryConfig.json (id="robot"), AbnormalChickenApiClient.ApiData
-- ----------------------------------------------------------------------------
DROP TABLE IF EXISTS robot_info;
CREATE TABLE robot_info (
  robot_id    VARCHAR(32)  NOT NULL                COMMENT '机器人IMEI/设备号(可能带前导B)',
  robot_code  BIGINT       DEFAULT NULL            COMMENT '机器人数字编码',
  robot_name  VARCHAR(64)  DEFAULT NULL            COMMENT '机器人名称',
  house_code  VARCHAR(16)  DEFAULT NULL            COMMENT '绑定栋舍编号',
  online      TINYINT      NOT NULL DEFAULT 0      COMMENT '在线状态(0离线 1在线)',
  bind_time   DATETIME     DEFAULT NULL            COMMENT '绑定时间',
  tenant_id   VARCHAR(20)  NOT NULL DEFAULT '000000' COMMENT '租户ID',
  PRIMARY KEY (robot_id),
  UNIQUE KEY uk_tenant_robot (tenant_id, robot_id),
  KEY idx_robot_house (house_code)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='机器人绑定关系表[源码直接引用]';

-- ----------------------------------------------------------------------------
-- 5. [由API DTO推断] robot_status_latest — 机器人最新遥测与车载环境快照表
-- 出处: Script/shiyanshi/RobotOpenApiClient.cs (RobotOpenStatusData / RobotOpenEnvironmentData)
-- ----------------------------------------------------------------------------
DROP TABLE IF EXISTS robot_status_latest;
CREATE TABLE robot_status_latest (
  robot_id           VARCHAR(32)  NOT NULL         COMMENT '机器人IMEI',
  robot_name         VARCHAR(64)  DEFAULT NULL     COMMENT '机器人名称',
  house_code         VARCHAR(16)  DEFAULT NULL     COMMENT '所属栋舍编号',
  tenant_id          VARCHAR(20)  NOT NULL DEFAULT '000000' COMMENT '租户ID',
  online             TINYINT      NOT NULL DEFAULT 0 COMMENT '是否在线(0否 1是)',
  report_time        BIGINT       DEFAULT NULL     COMMENT '上报时间戳(毫秒)',
  battery            INT          DEFAULT NULL     COMMENT '电量百分比(0~100)',
  task_index         INT          DEFAULT NULL     COMMENT '任务序号',
  lift_position      INT          DEFAULT 0        COMMENT '升降台位置(0待机/1~5低位/>5巡检段)',
  x                  DOUBLE       DEFAULT NULL     COMMENT 'SLAM地图X坐标',
  y                  DOUBLE       DEFAULT NULL     COMMENT 'SLAM地图Y坐标',
  angel              DOUBLE       DEFAULT NULL     COMMENT '航向角(弧度,保留API原始拼写)',
  speed              DOUBLE       DEFAULT NULL     COMMENT '运行速度(m/s)',
  charge_status      TINYINT      NOT NULL DEFAULT 0 COMMENT '充电状态(0未充电 1充电中)',
  inspection         INT          DEFAULT 0        COMMENT '巡检状态码',
  relay_json         VARCHAR(128) DEFAULT NULL     COMMENT '4路继电器布尔数组JSON',
  camera_status_json VARCHAR(128) DEFAULT NULL     COMMENT '8路摄像头布尔数组JSON',
  temperate          DECIMAL(5,2) DEFAULT NULL     COMMENT '车载温度℃(保留API原始拼写)',
  humidity           DECIMAL(5,2) DEFAULT NULL     COMMENT '车载湿度%',
  light              DECIMAL(8,2) DEFAULT NULL     COMMENT '车载光照lux',
  carbon_dioxide     DECIMAL(8,2) DEFAULT NULL     COMMENT '车载CO2(ppm)',
  ammonia            DECIMAL(6,2) DEFAULT NULL     COMMENT '车载氨气(ppm)',
  wind_speed         DECIMAL(6,2) DEFAULT NULL     COMMENT '车载风速(m/s)',
  pm10               DECIMAL(8,2) DEFAULT NULL     COMMENT '车载PM10',
  pm25               DECIMAL(8,2) DEFAULT NULL     COMMENT '车载PM2.5',
  tsp                DECIMAL(8,2) DEFAULT NULL     COMMENT '车载TSP(旧接口PM2.5兼容字段)',
  message            VARCHAR(255) DEFAULT NULL     COMMENT '附加状态信息',
  update_time        DATETIME     DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP COMMENT '最后更新时间',
  PRIMARY KEY (robot_id),
  KEY idx_robot_status_house (tenant_id, house_code)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='机器人实时状态与车载环境快照表[由API DTO推断]';

-- ----------------------------------------------------------------------------
-- 6. [由API DTO推断] inspection_exception — 巡检异常鸡只记录表(增量事实表)
-- 出处: Script/yichangweizhi/AbnormalChickenApiClient.cs & AbnormalVisualizer.cs
-- 说明:
--   - exception_type_id: 1=死鸡异常, 4=声音异常, 5=张嘴异常, 6=停产异常
--   - 客户端落位映射: exception_col_no -> 列(C), exception_row_no -> 组(G), exception_tier_no -> 层(T)
--   - pos_x / pos_y / judgment_value 采用宽松 VARCHAR(32) 贴合接口实测字符串返回
-- ----------------------------------------------------------------------------
DROP TABLE IF EXISTS inspection_exception;
CREATE TABLE inspection_exception (
  inspection_exception_id  BIGINT       NOT NULL AUTO_INCREMENT COMMENT '异常记录主键(afterId增量游标)',
  robot_imei               VARCHAR(32)  DEFAULT NULL            COMMENT '巡检机器人IMEI',
  house_code               VARCHAR(16)  NOT NULL                COMMENT '所属栋舍编号',
  tenant_id                VARCHAR(20)  NOT NULL DEFAULT '000000' COMMENT '租户ID',
  exception_type_id        INT          DEFAULT NULL            COMMENT '异常类型ID(1死鸡 4声音 5张嘴 6停产)',
  exception_type_name      VARCHAR(64)  DEFAULT NULL            COMMENT '异常类型名称',
  exception_pos_x          VARCHAR(32)  DEFAULT NULL            COMMENT 'SLAM X坐标(实测为字符串)',
  exception_pos_y          VARCHAR(32)  DEFAULT NULL            COMMENT 'SLAM Y坐标(实测为字符串)',
  exception_row_no         INT          DEFAULT NULL            COMMENT '组号G(实测可能为-2表示无效)',
  exception_col_no         INT          DEFAULT NULL            COMMENT '列号C(实测可能为NULL)',
  exception_tier_no        INT          DEFAULT NULL            COMMENT '层号T',
  exception_file_path      VARCHAR(255) DEFAULT NULL            COMMENT '图片URL前缀(含v_deadbroiler等类别目录)',
  exception_file_name      VARCHAR(255) DEFAULT NULL            COMMENT '检出图片文件名',
  exception_judgment_value VARCHAR(32)  DEFAULT NULL            COMMENT '置信度(实测为字符串或NULL)',
  sync_time                DATETIME     DEFAULT NULL            COMMENT '同步/检出时间',
  PRIMARY KEY (inspection_exception_id),
  KEY idx_inspection_tenant_house_id (tenant_id, house_code, inspection_exception_id),
  KEY idx_inspection_type (house_code, exception_type_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='巡检异常记录表[由API DTO推断]';

-- ----------------------------------------------------------------------------
-- 7. [由API DTO推断] monitor_point_latest — 固定环境监测点最新值表(UPSERT)
-- 出处: Resources/MonitoringPointConfig.json & FixedMonitoringPointApiClient.cs
-- ----------------------------------------------------------------------------
DROP TABLE IF EXISTS monitor_point_latest;
CREATE TABLE monitor_point_latest (
  point_id        VARCHAR(16)  NOT NULL                COMMENT '点位编号(P01~P04等)',
  point_name      VARCHAR(64)  DEFAULT NULL            COMMENT '点位名称(如 前区左侧)',
  house_code      VARCHAR(16)  NOT NULL DEFAULT ''     COMMENT '所属栋舍编号',
  tenant_id       VARCHAR(20)  NOT NULL DEFAULT '000000' COMMENT '租户ID',
  temperature     DECIMAL(5,2) DEFAULT NULL            COMMENT '温度(℃, 默认阈值18~28)',
  humidity        DECIMAL(5,2) DEFAULT NULL            COMMENT '湿度(%, 默认阈值45~70)',
  co2             DECIMAL(8,2) DEFAULT NULL            COMMENT 'CO2(ppm, 默认上限1500)',
  ammonia         DECIMAL(6,2) DEFAULT NULL            COMMENT '氨气(ppm, 默认上限15)',
  illuminance     DECIMAL(8,2) DEFAULT NULL            COMMENT '扩展指标: 光照(lux, 默认5~500)',
  wind_speed      DECIMAL(6,2) DEFAULT NULL            COMMENT '扩展指标: 风速(m/s, 默认0~1.5)',
  static_pressure DECIMAL(8,2) DEFAULT NULL            COMMENT '扩展指标: 静压(Pa)',
  sync_time       DATETIME     DEFAULT NULL            COMMENT '传感器采集时间',
  update_time     DATETIME     DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP COMMENT '入库更新时间(用于30s离线判定)',
  PRIMARY KEY (point_id, house_code),
  KEY idx_mp_latest_tenant (tenant_id, house_code)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='固定监测点最新环境数据表[由API DTO推断]';

-- ----------------------------------------------------------------------------
-- 8. [由API DTO推断] monitor_point_history — 固定环境监测点历史表
-- 出处: FixedMonitoringPointApiClient.cs & 30分钟历史趋势分析
-- ----------------------------------------------------------------------------
DROP TABLE IF EXISTS monitor_point_history;
CREATE TABLE monitor_point_history (
  id              BIGINT       NOT NULL AUTO_INCREMENT COMMENT '自增主键',
  point_id        VARCHAR(16)  NOT NULL                COMMENT '点位编号',
  house_code      VARCHAR(16)  NOT NULL DEFAULT ''     COMMENT '所属栋舍编号',
  tenant_id       VARCHAR(20)  NOT NULL DEFAULT '000000' COMMENT '租户ID',
  temperature     DECIMAL(5,2) DEFAULT NULL            COMMENT '温度(℃)',
  humidity        DECIMAL(5,2) DEFAULT NULL            COMMENT '湿度(%)',
  co2             DECIMAL(8,2) DEFAULT NULL            COMMENT 'CO2(ppm)',
  ammonia         DECIMAL(6,2) DEFAULT NULL            COMMENT '氨气(ppm)',
  illuminance     DECIMAL(8,2) DEFAULT NULL            COMMENT '光照(lux)',
  wind_speed      DECIMAL(6,2) DEFAULT NULL            COMMENT '风速(m/s)',
  static_pressure DECIMAL(8,2) DEFAULT NULL            COMMENT '静压(Pa)',
  sync_time       DATETIME     NOT NULL                COMMENT '传感器采集时间',
  PRIMARY KEY (id),
  KEY idx_mp_hist_point_time (point_id, house_code, sync_time)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='固定监测点历史环境数据表[由API DTO推断]';
