// DiaFxDataInfo.cpp : implementation file
//

#include "stdafx.h"
#include "DiaFxDataInfo.h"
#include "afxdialogex.h"
#include "Resource.h"
#include "crxDb.h"


// DiaFxDataInfo dialog

IMPLEMENT_DYNAMIC(DiaFxDataInfo, CDialogEx)

DiaFxDataInfo::DiaFxDataInfo(CWnd* pParent /*=NULL*/)
	: CDialogEx(DiaFxDataInfo::IDD, pParent)
{

}

DiaFxDataInfo::~DiaFxDataInfo()
{
}

void DiaFxDataInfo::DoDataExchange(CDataExchange* pDX)
{
	CDialogEx::DoDataExchange(pDX);
	DDX_Control(pDX, IDC_LIST_DATA, m_ctrDataList);
}


BEGIN_MESSAGE_MAP(DiaFxDataInfo, CDialogEx)
	ON_BN_CLICKED(IDC_BUTTON1, &DiaFxDataInfo::OnBnClickedButton1)
	ON_BN_CLICKED(IDC_BUTTON3, &DiaFxDataInfo::OnBnClickedButton3)
	ON_BN_CLICKED(IDC_BUTTON2, &DiaFxDataInfo::OnBnClickedButton2)
END_MESSAGE_MAP()


// DiaFxDataInfo message handlers
BOOL DiaFxDataInfo::OnInitDialog()
{
	CDialogEx::OnInitDialog();
	for (int i=0;i<m_vecData.size();i++)
	{
		FxData fxdata;
		CString listInfo;
			fxdata.dataType = m_vecData[i].dataType;
			switch(fxdata.dataType)
			{
			case DATATYPE_STR:
				fxdata.strValue = m_vecData[i].strValue;
				listInfo.Format(_T("字符串:%s"), fxdata.strValue);
				m_ctrDataList.AddString(listInfo);
				break;
			case DATATYPE_INT:
				fxdata.nValue = m_vecData[i].nValue;
				listInfo.Format(_T("整数:%d"), fxdata.nValue);
				m_ctrDataList.AddString(listInfo);
				break;
			case DATATYPE_DOUBLE:
				fxdata.dValue = m_vecData[i].dValue;
				listInfo.Format(_T("实数:%.2lf"), fxdata.dValue);
				m_ctrDataList.AddString(listInfo);
				break;
			case DATATYPE_PT:
				fxdata.ptValue.x = m_vecData[i].ptValue.x;
				fxdata.ptValue.y = m_vecData[i].ptValue.y;
				fxdata.ptValue.z = m_vecData[i].ptValue.z;
				listInfo.Format(_T("点坐标:(%.2lf, %.2lf, %.2lf)"), fxdata.ptValue.x, fxdata.ptValue.y, fxdata.ptValue.z);
				m_ctrDataList.AddString(listInfo);
				break;
			default:
				break;
			}
	}
	// TODO:  Add extra initialization here
	// 设置文本框的默认值
	UpdateData(FALSE);

	return TRUE;  // return TRUE unless you set the focus to a control
	// EXCEPTION: OCX Property Pages should return FALSE
}

void DiaFxDataInfo::OnBnClickedButton1()
{
	CDiaAddFxData diaAddFkData;
	FxData fxdata;
	CString listInfo;
	diaAddFkData.m_nType = 0;
 	if (IDOK == diaAddFkData.DoModal())
 	{
 		int nCount = diaAddFkData.m_nCount;
		fxdata.dataType = GetDataType(nCount);
		switch(nCount)
		{
		case 0:
			fxdata.strValue = diaAddFkData.m_strValue;
			m_vecData.push_back(fxdata);
			listInfo.Format(_T("字符串:%s"), fxdata.strValue);
			m_ctrDataList.AddString(listInfo);
			break;
		case 1:
			fxdata.nValue = diaAddFkData.m_nInt;
			listInfo.Format(_T("整数:%d"), fxdata.nValue);
			m_ctrDataList.AddString(listInfo);
			m_vecData.push_back(fxdata);
			break;
		case 2:
			fxdata.dValue = diaAddFkData.m_dValue;
			listInfo.Format(_T("实数:%.2lf"), fxdata.dValue);
			m_ctrDataList.AddString(listInfo);
			m_vecData.push_back(fxdata);
			break;
		case 3:
			fxdata.ptValue.x = diaAddFkData.m_dX;
			fxdata.ptValue.y = diaAddFkData.m_dY;
			fxdata.ptValue.z = diaAddFkData.m_dZ;
			listInfo.Format(_T("点坐标:(%.2lf, %.2lf, %.2lf)"), fxdata.ptValue.x, fxdata.ptValue.y, fxdata.ptValue.z);
			m_ctrDataList.AddString(listInfo);
			m_vecData.push_back(fxdata);
			break;
		default:
			break;
		}
 	}
	// TODO: Add your control notification handler code here
}


DATATYPE DiaFxDataInfo::GetDataType(int i_nCount)
{
	switch(i_nCount)
	{
	case 0:
		return DATATYPE_STR;
		break;
	case 1:
		return DATATYPE_INT;
		break;
	case 2:
		return DATATYPE_DOUBLE;
		break;
	case 3:
		return DATATYPE_PT;
		break;
	default:
		return DATATYPE_UNKOWN;
		break;
	}
}

void DiaFxDataInfo::OnBnClickedButton3()
{
	int nCount = m_ctrDataList.GetCurSel();
	if (nCount<0 || nCount >= m_vecData.size())
	{
		return;
	}
	CDiaAddFxData diaAddFkData;
	FxData fxdata = m_vecData[nCount];
	CString listInfo;
	switch(fxdata.dataType)
	{
	case DATATYPE_STR:
		diaAddFkData.m_nType = 0;
		diaAddFkData.m_strValue = fxdata.strValue;
		break;
	case  DATATYPE_INT:
		diaAddFkData.m_nType = 1;
		diaAddFkData.m_nInt = fxdata.nValue;
		break;
	case DATATYPE_DOUBLE:
		diaAddFkData.m_nType = 2;
		diaAddFkData.m_dValue = fxdata.dValue;
		break;
	case  DATATYPE_PT:
		diaAddFkData.m_nType = 3;
		diaAddFkData.m_dX = fxdata.ptValue.x;
		diaAddFkData.m_dY = fxdata.ptValue.y;
		diaAddFkData.m_dZ = fxdata.ptValue.z;
		break;
	default:
		return;
		break;
	}
	if (IDOK == diaAddFkData.DoModal())
	{
		int nItem = diaAddFkData.m_nCount;
		fxdata.dataType = GetDataType(nItem);
		switch(nItem)
		{
		case 0:
			fxdata.strValue = diaAddFkData.m_strValue;
			m_vecData[nCount] = fxdata;
			listInfo.Format(_T("字符串:%s"), fxdata.strValue);
			if (nCount == (m_vecData.size() - 1))
			{
				m_ctrDataList.DeleteString(nCount);
				m_ctrDataList.AddString(listInfo);
			}
			else
			{
				m_ctrDataList.DeleteString(nCount);
				m_ctrDataList.InsertString(nCount, listInfo);
			}
			break;
		case 1:
			fxdata.nValue = diaAddFkData.m_nInt;
			listInfo.Format(_T("整数:%d"), fxdata.nValue);
			if (nCount == (m_vecData.size() - 1))
			{
				m_ctrDataList.DeleteString(nCount);
				m_ctrDataList.AddString(listInfo);
			}
			else
			{
				m_ctrDataList.DeleteString(nCount);
				m_ctrDataList.InsertString(nCount, listInfo);
			}
			m_vecData[nCount] = fxdata;
			break;
		case 2:
			fxdata.dValue = diaAddFkData.m_dValue;
			listInfo.Format(_T("实数:%.2lf"), fxdata.dValue);
			if (nCount == (m_vecData.size() - 1))
			{
				m_ctrDataList.DeleteString(nCount);
				m_ctrDataList.AddString(listInfo);
			}
			else
			{
				m_ctrDataList.DeleteString(nCount);
				m_ctrDataList.InsertString(nCount, listInfo);
			}
			m_vecData[nCount] = fxdata;
			break;
		case 3:
			fxdata.ptValue.x = diaAddFkData.m_dX;
			fxdata.ptValue.y = diaAddFkData.m_dY;
			fxdata.ptValue.z = diaAddFkData.m_dZ;
			listInfo.Format(_T("点坐标:(%.2lf, %.2lf, %.2lf)"), fxdata.ptValue.x, fxdata.ptValue.y, fxdata.ptValue.z);
			if (nCount == (m_vecData.size() - 1))
			{
				m_ctrDataList.DeleteString(nCount);
				m_ctrDataList.AddString(listInfo);
			}
			else
			{
				m_ctrDataList.DeleteString(nCount);
				m_ctrDataList.InsertString(nCount, listInfo);
			}
			m_vecData[nCount] = fxdata;
			break;
		default:
			break;
		}
	}
	// TODO: Add your control notification handler code here
}


void DiaFxDataInfo::OnBnClickedButton2()
{
	// TODO: Add your control notification handler code here
	int nCount = m_ctrDataList.GetCurSel();
	if (nCount<0 || nCount >= m_vecData.size())
	{
		return;
	}
	m_ctrDataList.DeleteString(nCount);
	std::vector<FxData>::iterator itr = m_vecData.begin();
	int nItem = 0;
	while (itr!=m_vecData.end())
	{
		if (nItem == nCount)
		{
			m_vecData.erase(itr);
			break;
		}
		nItem++;
		itr++;//这里删除后迭代器会更新出错
	}
}
