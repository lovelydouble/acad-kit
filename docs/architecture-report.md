# AcadKit 架构分析报告（在线预览）

> 25 张图完整版。点击目录可跳转到对应页面；[下载 PDF 原版](acadkit-architecture-report.pdf) 可获得更清晰的矢量图和书签导航。

## 目录

- [一、项目概览](#page-01)
    - [1.1 定位与职责边界](#page-01)
    - [1.2 技术栈与依赖](#page-01)
    - [1.3 代码规模与目录](#page-01)
    - [1.4 三大支柱](#page-02)
- [二、总体架构](#page-02)
    - [2.1 分层架构图](#page-03)
    - [2.2 组件依赖关系](#page-03)
    - [2.3 部署与运行形态](#page-05)
    - [2.4 启动装配流程](#page-05)
- [三、核心组件（UML）](#page-06)
    - [3.1 事件与管道类图](#page-07)
    - [3.2 模块继承体系](#page-08)
    - [3.3 缓存体系类图](#page-09)
    - [3.4 上下文与作用域类图](#page-09)
    - [3.5 CAD 工具层](#page-11)
- [四、数据流转](#page-11)
    - [4.1 端到端数据流图](#page-12)
    - [4.2 命令生命周期时序图](#page-13)
    - [4.3 缓存读/写时序图](#page-14)
    - [4.4 持久化编码与存储布局](#page-15)
- [五、关键机制](#page-16)
    - [5.1 中间件管道（洋葱模型）](#page-16)
    - [5.2 路由、匹配与快速路径](#page-17)
    - [5.3 命令边界合并（P0′）](#page-17)
    - [5.4 撤销/重做一致性](#page-19)
    - [5.5 多文档隔离与 ABA 防护](#page-20)
    - [5.6 异常隔离与内存安全](#page-21)
- [六、设计思想总结](#page-21)
- [七、使用场景](#page-22)
    - [7.1 适用场景与不适用场景](#page-22)
    - [7.2 场景 → 能力映射](#page-23)
    - [7.3 五步接入指南](#page-24)
- [八、风险与改进建议](#page-24)
- [九、三大设计初衷能力评估](#page-25)
- [附录：图表清单](#page-25)

## 报告正文

<a id="page-01"></a>
### 第 1 页 / 共 26 页

![第 1 页](report-pages/page-01.jpg)


<a id="page-02"></a>
### 第 2 页 / 共 26 页

![第 2 页](report-pages/page-02.jpg)


<a id="page-03"></a>
### 第 3 页 / 共 26 页

![第 3 页](report-pages/page-03.jpg)


<a id="page-04"></a>
### 第 4 页 / 共 26 页

![第 4 页](report-pages/page-04.jpg)


<a id="page-05"></a>
### 第 5 页 / 共 26 页

![第 5 页](report-pages/page-05.jpg)


<a id="page-06"></a>
### 第 6 页 / 共 26 页

![第 6 页](report-pages/page-06.jpg)


<a id="page-07"></a>
### 第 7 页 / 共 26 页

![第 7 页](report-pages/page-07.jpg)


<a id="page-08"></a>
### 第 8 页 / 共 26 页

![第 8 页](report-pages/page-08.jpg)


<a id="page-09"></a>
### 第 9 页 / 共 26 页

![第 9 页](report-pages/page-09.jpg)


<a id="page-10"></a>
### 第 10 页 / 共 26 页

![第 10 页](report-pages/page-10.jpg)


<a id="page-11"></a>
### 第 11 页 / 共 26 页

![第 11 页](report-pages/page-11.jpg)


<a id="page-12"></a>
### 第 12 页 / 共 26 页

![第 12 页](report-pages/page-12.jpg)


<a id="page-13"></a>
### 第 13 页 / 共 26 页

![第 13 页](report-pages/page-13.jpg)


<a id="page-14"></a>
### 第 14 页 / 共 26 页

![第 14 页](report-pages/page-14.jpg)


<a id="page-15"></a>
### 第 15 页 / 共 26 页

![第 15 页](report-pages/page-15.jpg)


<a id="page-16"></a>
### 第 16 页 / 共 26 页

![第 16 页](report-pages/page-16.jpg)


<a id="page-17"></a>
### 第 17 页 / 共 26 页

![第 17 页](report-pages/page-17.jpg)


<a id="page-18"></a>
### 第 18 页 / 共 26 页

![第 18 页](report-pages/page-18.jpg)


<a id="page-19"></a>
### 第 19 页 / 共 26 页

![第 19 页](report-pages/page-19.jpg)


<a id="page-20"></a>
### 第 20 页 / 共 26 页

![第 20 页](report-pages/page-20.jpg)


<a id="page-21"></a>
### 第 21 页 / 共 26 页

![第 21 页](report-pages/page-21.jpg)


<a id="page-22"></a>
### 第 22 页 / 共 26 页

![第 22 页](report-pages/page-22.jpg)


<a id="page-23"></a>
### 第 23 页 / 共 26 页

![第 23 页](report-pages/page-23.jpg)


<a id="page-24"></a>
### 第 24 页 / 共 26 页

![第 24 页](report-pages/page-24.jpg)


<a id="page-25"></a>
### 第 25 页 / 共 26 页

![第 25 页](report-pages/page-25.jpg)


<a id="page-26"></a>
### 第 26 页 / 共 26 页

![第 26 页](report-pages/page-26.jpg)

