-- ============================================================================
-- 鸡舍数字孪生系统（PoultryTwin）· 联调演示初始数据脚本 (seed_demo_data.sql)
-- 归档编号: 1.3.6 数据库
-- 使用说明: 先执行 schema.sql，再执行本脚本导入联调演示数据。
--           演示数值与源码 FixedMonitoringPointSystem.FillDemoData()、
--           DatabaseQueryConfig.json 与 AbnormalVisualizer.cs 保持一致，
--           敏感客户端密钥与真实设备号均已采用占位/演示值。
-- ============================================================================

USE poultry_twin;

-- 1. 系统字典（对应 DatabaseTableDemo.cs 默认联调查询 dict_type = 'sys_normal_disable'）
INSERT INTO sys_dict_data (dict_code, dict_label, dict_value, dict_type, status) VALUES
  (1, '正常', '0', 'sys_normal_disable', '0'),
  (2, '停用', '1', 'sys_normal_disable', '0'),
  (3, '死鸡异常', '1', 'inspection_exception_type', '0'),
  (4, '声音异常', '4', 'inspection_exception_type', '0'),
  (5, '张嘴异常', '5', 'inspection_exception_type', '0'),
  (6, '停产异常', '6', 'inspection_exception_type', '0');

-- 2. 示例登录客户端（生产环境请替换为后端实际 sys_client 记录）
INSERT INTO sys_client (client_id, client_key, client_secret, grant_type, device_type, status) VALUES
  ('demo_poultry_twin_client', 'poultry_twin', '{CLIENT_SECRET}', 'password', 'pc', '0');

-- 3. 示例栋舍台账（对应 DatabaseQueryConfig.json 中 house_code = '50' 等）
INSERT INTO sys_house (house_code, house_name, status, tenant_id) VALUES
  ('45', '1号示范栋舍', '0', '000000'),
  ('49', '5号示范栋舍', '0', '000000'),
  ('50', '6号示范栋舍', '0', '000000');

-- 4. 示例机器人绑定关系（使用脱敏示例设备号，部署时替换为真实 IMEI）
INSERT INTO robot_info (robot_id, robot_code, robot_name, house_code, online, bind_time, tenant_id) VALUES
  ('DEMO_ROBOT_IMEI_01', 10001, '6号栋巡检车', '50', 1, '2026-06-01 08:00:00', '000000'),
  ('DEMO_ROBOT_IMEI_02', 10002, '5号栋巡检车', '49', 1, '2026-06-01 08:00:00', '000000'),
  ('DEMO_ROBOT_IMEI_03', 10003, '1号栋巡检车', '45', 0, '2026-06-01 08:00:00', '000000');

-- 5. 示例机器人实时状态快照（含 4 路继电器与 8 路摄像头状态）
INSERT INTO robot_status_latest (
  robot_id, robot_name, house_code, tenant_id, online, report_time,
  battery, task_index, lift_position, x, y, angel, speed, charge_status, inspection,
  relay_json, camera_status_json,
  temperate, humidity, light, carbon_dioxide, ammonia, wind_speed, pm10, pm25, tsp, message
) VALUES (
  'DEMO_ROBOT_IMEI_01', '6号栋巡检车', '50', '000000', 1, 1780272000000,
  92, 1, 12, 2.450, 1.120, 0.000, 0.35, 0, 1,
  '[true,true,true,true]', '[true,true,true,true,true,true,true,true]',
  25.20, 59.00, 265.00, 680.00, 1.20, 0.85, 18.00, 12.00, 12.00, '巡检中'
);

-- 6. 示例巡检异常记录（覆盖全部 4 类异常: 1死鸡 / 4声音 / 5张嘴 / 6停产）
--    注意: exception_col_no -> 列(C, 1..7), exception_row_no -> 组(G, 1..63), exception_tier_no -> 层(T, 1..4)
INSERT INTO inspection_exception (
  inspection_exception_id, robot_imei, house_code, tenant_id,
  exception_type_id, exception_type_name,
  exception_pos_x, exception_pos_y,
  exception_row_no, exception_col_no, exception_tier_no,
  exception_file_path, exception_file_name, exception_judgment_value, sync_time
) VALUES
  (300001, 'DEMO_ROBOT_IMEI_01', '50', '000000', 1, '死鸡异常', '2.100', '1.050', 5,  1, 2, 'https://example.com/images/v_deadbroiler',      'd1.jpg', '0.94', '2026-06-01 09:10:12'),
  (300002, 'DEMO_ROBOT_IMEI_01', '50', '000000', 5, '张嘴异常', '2.800', '1.420', 12, 2, 3, 'https://example.com/images/v_openmouthed',      'd2.jpg', '0.88', '2026-06-01 09:11:05'),
  (300003, 'DEMO_ROBOT_IMEI_01', '50', '000000', 4, '声音异常', '3.250', '1.900', 21, 3, 1, 'https://example.com/images/w_unhealthybroiler', 'd3.jpg', '0.83', '2026-06-01 09:12:40'),
  (300004, 'DEMO_ROBOT_IMEI_01', '50', '000000', 6, '停产异常', '3.900', '2.310', 34, 4, 4, 'https://example.com/images/v_stoppedlaying',    'd4.jpg', '0.91', '2026-06-01 09:14:18');

-- 7. 示例固定环境监测点最新值（与 FixedMonitoringPointSystem.FillDemoData() 数值公式一致）
INSERT INTO monitor_point_latest (
  point_id, point_name, house_code, tenant_id,
  temperature, humidity, co2, ammonia, illuminance, wind_speed, static_pressure, sync_time
) VALUES
  ('P01', '前区左侧', '50', '000000', 24.30, 58.00, 640.00, 0.90, 260.00, 0.45, 18.00, '2026-06-01 09:15:00'),
  ('P02', '前区右侧', '50', '000000', 25.20, 60.60, 730.00, 1.50, 272.00, 0.52, 18.50, '2026-06-01 09:15:00'),
  ('P03', '后区左侧', '50', '000000', 26.10, 63.20, 820.00, 2.10, 284.00, 0.60, 19.20, '2026-06-01 09:15:00'),
  ('P04', '后区右侧', '50', '000000', 27.00, 65.80, 910.00, 2.70, 296.00, 0.68, 19.80, '2026-06-01 09:15:00');

-- 8. 示例监测点历史记录（P01 连续采样示例）
INSERT INTO monitor_point_history (
  point_id, house_code, tenant_id,
  temperature, humidity, co2, ammonia, illuminance, wind_speed, static_pressure, sync_time
) VALUES
  ('P01', '50', '000000', 24.10, 57.60, 625.00, 0.85, 258.00, 0.42, 17.80, '2026-06-01 09:05:00'),
  ('P01', '50', '000000', 24.20, 57.80, 632.00, 0.88, 259.00, 0.44, 17.90, '2026-06-01 09:10:00'),
  ('P01', '50', '000000', 24.30, 58.00, 640.00, 0.90, 260.00, 0.45, 18.00, '2026-06-01 09:15:00');
